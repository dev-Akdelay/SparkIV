/**********************************************************************\

 RageLib - SparkIV
 GTA VI script bytecode decoding.

 GTA VI's script interpreter executes encoded bytecode directly. An
 instruction is a 16-bit opcode word followed by its operand bytes:

   opcode           = (word * Mo) mod 0x10000
   operand byte i   = ((byte ^ K[i]) * Mb) mod 0x100      (i = 0..7)

 Mo, Mb and the 8-byte K are taken from the user's own game executable:
 they are read where the interpreter's instruction fetch uses them, found by
 code signature. SparkIV ships no key material.

 Natives are called by the RVA of their handler in the executable; the
 handler writes its own 64-bit hash when called with a negative argument
 count, which is how the hash of a called native is recovered here.

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU General Public License as published by
 the Free Software Foundation, either version 3 of the License, or
 (at your option) any later version.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU General Public License for more details.

\**********************************************************************/

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace RageLib.GtaVI.Scripting
{
  /// <summary>Decodes GTA VI script bytecode with constants read from the game executable.</summary>
  public sealed class ScriptCodecVI
  {
    /// <summary>Multiplier that turns a stored opcode word into the opcode (mod 2^16).</summary>
    public ushort OpcodeMultiplier { get; private set; }

    /// <summary>Multiplier applied to an operand byte after the key XOR (mod 2^8).</summary>
    public byte OperandMultiplier { get; private set; }

    /// <summary>The per-position operand key (8 bytes).</summary>
    public byte[] OperandKey { get; private set; }

    /// <summary>The executable's preferred image base.</summary>
    public ulong ImageBase { get; private set; }

    public string ExecutablePath { get; private set; }

    private byte[] _exe;
    private Section[] _sections;
    private RageLib.GtaVI.Pc.Ps5Eboot _self;

    /// <summary>Whether the constants come from the PS5 build's eboot.bin.</summary>
    public bool IsPlayStation5 => _self != null;
    private readonly Dictionary<uint, ulong> _nativeHashes = new Dictionary<uint, ulong>();

    private struct Section
    {
      public string Name;
      public uint Va, VSize, Raw, RawSize;
    }

    private static readonly object CacheLock = new object();
    private static string _cachedPath;
    private static ScriptCodecVI _cached;

    /// <summary>Reads (and caches) the decoding constants from <paramref name="exePath"/>.</summary>
    public static ScriptCodecVI FromExecutable(string exePath)
    {
      lock (CacheLock)
      {
        if (_cached != null && string.Equals(_cachedPath, exePath, StringComparison.OrdinalIgnoreCase))
          return _cached;
        var codec = new ScriptCodecVI { ExecutablePath = exePath, _exe = System.IO.File.ReadAllBytes(exePath) };
        // the PS5 build's eboot.bin (a decrypted SELF): the same interpreter and constants, compiled by clang;
        // addresses are virtual addresses (the image is position independent, base 0)
        codec._self = RageLib.GtaVI.Pc.Ps5Eboot.Open(codec._exe);
        if (codec._self == null)
          codec.ParsePe();
        codec.FindConstants();
        _cached = codec;
        _cachedPath = exePath;
        return codec;
      }
    }

    public int DecodeOpcode(byte lo, byte hi) => ((lo | (hi << 8)) * OpcodeMultiplier) & 0xFFFF;

    /// <summary>The key for operand bytes 8..15 (long instructions decode their second half with it).</summary>
    public byte[] OperandKey2 { get; private set; }

    public byte DecodeOperand(int index, byte value) =>
      (byte)(((value ^ (index < 8 ? OperandKey : OperandKey2)[index & 7]) * OperandMultiplier) & 0xFF);

    // ── PE ──────────────────────────────────────────────────────────────

    private void ParsePe()
    {
      var d = _exe;
      int pe = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(0x3C));
      if (pe <= 0 || pe + 24 > d.Length || BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pe)) != 0x00004550)
        throw new InvalidDataException("The GTA VI executable is not a PE file.");
      int coff = pe + 4;
      int count = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(coff + 2));
      int optSize = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(coff + 16));
      int opt = coff + 20;
      if (BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(opt)) != 0x20B)
        throw new InvalidDataException("The GTA VI executable is not a 64-bit PE file.");
      ImageBase = BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(opt + 24));
      int so = opt + optSize;
      _sections = new Section[count];
      for (int i = 0; i < count; i++)
      {
        int o = so + i * 40;
        _sections[i] = new Section
        {
          Name = System.Text.Encoding.ASCII.GetString(d, o, 8).TrimEnd('\0'),
          VSize = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 8)),
          Va = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 12)),
          RawSize = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 16)),
          Raw = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 20)),
        };
      }
    }

    /// <summary>File offset of an RVA, or -1 when it is not backed by file data.</summary>
    private long RvaToRaw(uint rva)
    {
      if (_self != null) return _self.FileOffset(rva);
      foreach (var s in _sections)
        if (rva >= s.Va && rva < s.Va + Math.Max(s.VSize, s.RawSize))
        {
          uint off = rva - s.Va;
          return off < s.RawSize ? s.Raw + off : -1;
        }
      return -1;
    }

    private uint RawToRva(long raw)
    {
      if (_self != null) return _self.VirtualAddress(raw) is ulong v ? (uint)v : 0;
      foreach (var s in _sections)
        if (raw >= s.Raw && raw < s.Raw + s.RawSize)
          return (uint)(s.Va + (raw - s.Raw));
      return 0;
    }

    // ── signatures ──────────────────────────────────────────────────────

    /// <summary>Byte pattern match with wildcards (-1).</summary>
    private static bool Match(byte[] d, long at, int[] pattern)
    {
      if (at < 0 || at + pattern.Length > d.Length) return false;
      for (int i = 0; i < pattern.Length; i++)
        if (pattern[i] >= 0 && d[at + i] != pattern[i]) return false;
      return true;
    }

    private static readonly int[] DispatchSig =
      // imul eax, eax, imm32 ; movzx ebx, ax ; jmp qword ptr [r12 + rbx*8]
      { 0x69, 0xC0, -1, -1, 0x00, 0x00, 0x0F, 0xB7, 0xD8, 0x41, 0xFF, 0x24, 0xDC };
    private static readonly int[] DispatchClangSig =
      // clang (PS5): imul eax, eax, imm32 ; movzx r13d, ax ; jmp qword ptr [rsi + r13*8]
      { 0x69, 0xC0, -1, -1, 0x00, 0x00, 0x44, 0x0F, 0xB7, -1, 0x42, 0xFF, 0x24, -1 };
    private static readonly int[] OperandSig =
      // vpxor xmm0,xmm0,[rip+K] ; vpmovzxbw xmm0,xmm0 ; vpmullw xmm0,xmm0,xmm6 ; vpshufb xmm0,xmm0,[rip+x]
      { 0xC5, 0xF9, 0xEF, 0x05, -1, -1, -1, -1, 0xC4, 0xE2, 0x79, 0x30, 0xC0, 0xC5, 0xF9, 0xD5, 0xC6, 0xC4, 0xE2, 0x79, 0x00, 0x05 };
    private static readonly int[] MultiplierSig =
      // vpbroadcastw xmm6, word ptr [rip+M]
      { 0xC4, 0xE2, 0x79, 0x79, 0x35, -1, -1, -1, -1 };
    private static readonly int[] MultiplierAnySig =
      // vpbroadcastw xmmN, word ptr [rip+M] (the ModRM byte is checked separately)
      { 0xC4, 0xE2, 0x79, 0x79, -1, -1, -1, -1, -1 };

    private void FindConstants()
    {
      long lo, hi;
      if (_self != null)
      {
        var code = _self.CodeSegment;
        if (code.Size == 0) throw new InvalidDataException("The eboot.bin has no code segment.");
        lo = code.File; hi = code.File + code.Size - 16;
      }
      else
      {
        Section text = Array.Find(_sections, s => s.Name == ".text");
        if (text.RawSize == 0) throw new InvalidDataException("The GTA VI executable has no .text section.");
        lo = text.Raw; hi = text.Raw + text.RawSize - 16;
      }
      long dispatch = -1;
      for (long p = lo; p < hi; p++)
      {
        if (_exe[p] != 0x69 || !Match(_exe, p, _self != null ? DispatchClangSig : DispatchSig)) continue;
        if (dispatch >= 0) throw new InvalidDataException("The script interpreter is ambiguous in this executable.");
        dispatch = p;
      }
      if (dispatch < 0) throw new InvalidDataException("The script interpreter was not found in this executable (unsupported build).");
      OpcodeMultiplier = BinaryPrimitives.ReadUInt16LittleEndian(_exe.AsSpan((int)dispatch + 2));

      long opnd = -1;
      for (long p = dispatch; p > dispatch - 0x400 && opnd < 0; p--)
        if (Match(_exe, p, OperandSig)) opnd = p;
      long mult = -1;
      for (long p = dispatch; p > dispatch - 0x800 && mult < 0; p--)
        if (Match(_exe, p, MultiplierSig)) mult = p;
      // clang (PS5) broadcasts into another register (xmm1) and keeps it on the stack: any
      // vpbroadcastw xmmN, word ptr [rip+M] before the dispatch
      for (long p = dispatch; mult < 0 && p > dispatch - 0x800; p--)
        if (Match(_exe, p, MultiplierAnySig) && (_exe[p + 4] & 0xC7) == 0x05) mult = p;
      if (opnd < 0 || mult < 0)
        throw new InvalidDataException("The script operand decoder was not found in this executable (unsupported build).");

      uint keyRva = (uint)(RawToRva(opnd) + 8 + BinaryPrimitives.ReadInt32LittleEndian(_exe.AsSpan((int)opnd + 4)));
      uint mulRva = (uint)(RawToRva(mult) + 9 + BinaryPrimitives.ReadInt32LittleEndian(_exe.AsSpan((int)mult + 5)));
      long keyRaw = RvaToRaw(keyRva), mulRaw = RvaToRaw(mulRva);
      if (keyRaw < 0 || mulRaw < 0) throw new InvalidDataException("The script decoding constants are not in the executable's file data.");
      OperandKey = _exe.AsSpan((int)keyRaw, 8).ToArray();
      OperandMultiplier = _exe[mulRaw];
      if ((OpcodeMultiplier & 1) == 0 || (OperandMultiplier & 1) == 0)
        throw new InvalidDataException("The script decoding constants found are not invertible (unsupported build).");

      // Second-half key: handlers of long instructions decode operand bytes 8..15 with
      //   vmovq xmm0, [rsi+8] ; ... ; vpxor xmm0, xmm0, [rip+K2]
      OperandKey2 = OperandKey;
      for (long p = Math.Max(lo, dispatch - 0x10000); p < Math.Min(hi, dispatch + 0x10000); p++)
      {
        if (!Match(_exe, p, Key2LoadSig) && !Match(_exe, p, Key2LoadClangSig)) continue;
        long x = -1;
        for (long q = p + 5; q < p + 28 && x < 0; q++)
          if (Match(_exe, q, Key2XorSig)) x = q;
        if (x < 0) continue;
        uint k2Rva = (uint)(RawToRva(x) + 8 + BinaryPrimitives.ReadInt32LittleEndian(_exe.AsSpan((int)x + 4)));
        long k2Raw = RvaToRaw(k2Rva);
        if (k2Raw < 0) continue;
        var k2 = _exe.AsSpan((int)k2Raw, 8).ToArray();
        // The same load also starts the next-instruction decode of 8-byte instructions (key K): skip those.
        if (k2.AsSpan().SequenceEqual(OperandKey)) continue;
        OperandKey2 = k2;
        break;
      }
    }

    private static readonly int[] Key2LoadSig = { 0xC5, 0xFA, 0x7E, 0x46, 0x08 };          // vmovq xmm0, [rsi+8]
    private static readonly int[] Key2LoadClangSig = { 0xC4, 0xC1, 0x7A, 0x7E, 0x43, 0x08 }; // vmovq xmm0, [r11+8] (PS5)
    private static readonly int[] Key2XorSig = { 0xC5, 0xF9, 0xEF, 0x05, -1, -1, -1, -1 };  // vpxor xmm0, xmm0, [rip+x]

    // ── natives ─────────────────────────────────────────────────────────

    /// <summary>
    /// The 64-bit hash of the native whose handler is at <paramref name="rva"/>, or null.
    /// The handler starts by testing the argument count (cmp dword [rcx+10h],0) and, when
    /// it is negative, branches to a block that stores its hash (movabs reg, hash).
    /// </summary>
    public ulong? NativeHash(uint rva)
    {
      lock (_nativeHashes)
      {
        if (_nativeHashes.TryGetValue(rva, out ulong cached)) return cached == 0 ? null : cached;
        ulong h = FindNativeHash(rva);
        _nativeHashes[rva] = h;
        return h == 0 ? null : h;
      }
    }

    private ulong FindNativeHash(uint rva)
    {
      long raw = RvaToRaw(rva);
      if (raw < 0) return 0;
      var d = _exe;
      // MSVC (Xbox): the context is in rcx, cmp dword [rcx+10h],0. clang (PS5): it is in rdi (cmp dword [rdi+10h],0).
      // A handler that saves xmm registers first has the compare 0x40 bytes in (on the Xbox too: the 0x30 window
      // missed two natives called 390 times in the story scripts), and the hash block can be 0x80 bytes long.
      byte reg = _self != null ? (byte)0x7F : (byte)0x79;
      const int window = 0x60, blockWindow = 0x80;
      for (long p = raw; p < raw + window && p + 4 < d.Length; p++)
      {
        if (d[p] != 0x83 || d[p + 1] != reg || d[p + 2] != 0x10 || d[p + 3] != 0x00) continue;
        for (long q = p + 4; q < p + 16 && q + 6 < d.Length; q++)
        {
          long target;
          if (d[q] == 0x78) target = q + 2 + (sbyte)d[q + 1];
          else if (d[q] == 0x0F && d[q + 1] == 0x88) target = q + 6 + BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan((int)q + 2));
          else continue;
          for (long t = target; t >= 0 && t < target + blockWindow && t + 10 <= d.Length; t++)
            if ((d[t] == 0x48 || d[t] == 0x49) && d[t + 1] >= 0xB8 && d[t + 1] <= 0xBF)
              return BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan((int)t + 2));
        }
        break;
      }
      return 0;
    }
  }
}
