/**********************************************************************\

 RageLib - SparkIV
 The cipher of GTA VI save games (the body of a slot save).

 The tables, the key and the IV are NEVER shipped by SparkIV; they are found in
 the user's own game executable (see SaveExecutable). A user must own the game.

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU General Public License as published by
 the Free Software Foundation, either version 3 of the License, or
 (at your option) any later version.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU General Public License for more details.

\**********************************************************************/

#nullable enable

using System;
using System.Buffers.Binary;
using System.IO;

namespace RageLib.GtaVI.Save
{
  /// <summary>
  /// The save body cipher: the game's 14-round table block cipher (the one its encrypted archive members use, with
  /// its own table set and key) in counter mode, with a constant IV and a big-endian 128-bit counter. Encrypting and
  /// decrypting are the same operation.
  /// </summary>
  public sealed class SaveCipher
  {
    /// <summary>The save key's id in the game's key table (two records: tag 2 and tag 3; the save uses tag 3).</summary>
    public const uint KeyId = 0xC3;
    private const int KeyBlobSize = 0x10F4;

    private static readonly int[] RoundOrder = { 0, 5, 10, 15, 3, 4, 9, 14, 2, 7, 8, 13, 1, 6, 11, 12 };
    private static readonly int[] OutputOrder = { 0, 5, 10, 15, 4, 9, 14, 3, 8, 13, 2, 7, 12, 1, 6, 11 };

    private readonly byte[] _input;   // 16 x 256 round-1 byte tables
    private readonly uint[] _mixed;   // 16 x 256 middle-round tables
    private readonly uint[] _words;   // 60 round-key words
    private readonly byte[] _output;  // 16 x 256 final byte tables
    public byte[] Iv { get; }

    private SaveCipher(byte[] input, uint[] mixed, uint[] words, byte[] output, byte[] iv)
    {
      _input = input;
      _mixed = mixed;
      _words = words;
      _output = output;
      Iv = iv;
    }

    /// <summary>
    /// Finds the cipher in the executable: the key record (tag 3, id 0xC3), the code that checks the key's kind, the
    /// block function its counter loop calls (its first table read names the tables) and the IV the save code passes
    /// with the key id. Throws InvalidDataException if a step finds nothing.
    /// </summary>
    public static SaveCipher Find(SaveExecutable exe)
    {
      long blob = exe.FindKey(0x03000000, KeyId, KeyBlobSize);
      if (blob < 0) throw new InvalidDataException("The save key is not in this executable.");
      uint kind = BitConverter.ToUInt32(exe.Data, (int)blob);

      // cmp eax, <kind> in the key's setup; its counter loop follows and calls the block function:
      // mov r8, r14 / mov rdx, rbx / mov rcx, rbx / call rel32
      var cmp = new byte[5];
      cmp[0] = 0x3D;
      BitConverter.TryWriteBytes(cmp.AsSpan(1), kind);
      byte[] loopCall = { 0x4D, 0x8B, 0xC6, 0x48, 0x8B, 0xD3, 0x48, 0x8B, 0xCB, 0xE8 };
      long block = -1;
      foreach (long at in exe.FindInCode(cmp))
      {
        int end = (int)Math.Min(exe.Data.Length, at + 0x1000);
        int i = exe.Data.AsSpan((int)at, end - (int)at).IndexOf(loopCall);
        if (i < 0) continue;
        long rva = exe.RelTarget(at + i + loopCall.Length);
        if (rva > 0) { block = exe.Offset((ulong)rva); break; }
      }
      if (block < 0) throw new InvalidDataException("The save cipher's block function was not found.");

      // lea r13, [rip - <its own rva>] (r13 = image base), then movzx ebp, byte [rax + r13 + <input tables>]
      long inputRva = -1;
      bool baseFound = false;
      for (int k = 0; k < 0x60; k++)
      {
        long o = block + k;
        if (exe.Data[o] == 0x4C && exe.Data[o + 1] == 0x8D && exe.Data[o + 2] == 0x2D)
          baseFound = exe.RelTarget(o + 3) == 0;
        if (exe.Data[o] == 0x0F && exe.Data[o + 1] == 0xB6 && exe.Data[o + 2] == 0xAC && exe.Data[o + 3] == 0x28)
        {
          inputRva = BitConverter.ToUInt32(exe.Data, (int)o + 4);
          break;
        }
      }
      if (!baseFound || inputRva <= 0) throw new InvalidDataException("The save cipher's tables were not found.");

      byte[]? input = exe.Read((ulong)inputRva, 0x1000);
      byte[]? mixedBytes = exe.Read((ulong)inputRva + 0x1000, 0x4000);
      if (input == null || mixedBytes == null) throw new InvalidDataException("The save cipher's tables are outside the file.");
      var seen = new bool[256];
      for (int v = 0; v < 256; v++) seen[input[v]] = true;
      foreach (bool s in seen) if (!s) throw new InvalidDataException("The save cipher's first table is no permutation.");
      var mixed = new uint[0x1000];
      for (int v = 0; v < mixed.Length; v++) mixed[v] = BitConverter.ToUInt32(mixedBytes, v * 4);

      var words = new uint[60];
      for (int v = 0; v < 60; v++) words[v] = BitConverter.ToUInt32(exe.Data, (int)blob + 4 + v * 4);
      var output = new byte[0x1000];
      Array.Copy(exe.Data, blob + 244, output, 0, 0x1000);

      // lea rcx, [rip + iv] / mov r8d, 0xC3: the save code passes the IV with the key id
      byte[] ivPattern = { 0x41, 0xB8, (byte)KeyId, 0, 0, 0 };
      byte[]? iv = null;
      foreach (long at in exe.FindInCode(ivPattern))
      {
        long lea = at - 7;
        if (lea < 0 || exe.Data[lea] != 0x48 || exe.Data[lea + 1] != 0x8D || exe.Data[lea + 2] != 0x0D) continue;
        long rva = exe.RelTarget(lea + 3);
        if (rva > 0 && (iv = exe.Read((ulong)rva, 16)) != null) break;
      }
      if (iv == null) throw new InvalidDataException("The save cipher's IV was not found.");
      return new SaveCipher(input, mixed, words, output, iv);
    }

    private void Block(ReadOnlySpan<byte> input, Span<byte> output)
    {
      Span<byte> state = stackalloc byte[16];
      Span<uint> m = stackalloc uint[16];
      for (int i = 0; i < 16; i++) state[i] = _input[i * 256 + input[i]];
      for (int g = 0; g < 4; g++)
        BinaryPrimitives.WriteUInt32BigEndian(state.Slice(g * 4, 4), BinaryPrimitives.ReadUInt32BigEndian(state.Slice(g * 4, 4)) ^ _words[g]);
      for (int round = 1; round <= 13; round++)
      {
        for (int i = 0; i < 16; i++) m[i] = _mixed[i * 256 + state[i]];
        for (int g = 0; g < 4; g++)
        {
          int j = g * 4;
          uint w = m[RoundOrder[j]] ^ m[RoundOrder[j + 1]] ^ m[RoundOrder[j + 2]] ^ m[RoundOrder[j + 3]] ^ _words[round * 4 + g];
          BinaryPrimitives.WriteUInt32BigEndian(state.Slice(j, 4), w);
        }
      }
      for (int i = 0; i < 16; i++) output[i] = _output[i * 256 + state[OutputOrder[i]]];
    }

    /// <summary>Encrypts or decrypts <paramref name="data"/> in place (counter from the IV, block 0 at offset 0).</summary>
    public void Apply(Span<byte> data)
    {
      Span<byte> counter = stackalloc byte[16];
      Span<byte> mask = stackalloc byte[16];
      UInt128 initial = BinaryPrimitives.ReadUInt128BigEndian(Iv);
      for (int pos = 0, blockIndex = 0; pos < data.Length; pos += 16, blockIndex++)
      {
        BinaryPrimitives.WriteUInt128BigEndian(counter, initial + (uint)blockIndex);
        Block(counter, mask);
        int count = Math.Min(16, data.Length - pos);
        for (int k = 0; k < count; k++) data[pos + k] ^= mask[k];
      }
    }
  }
}
