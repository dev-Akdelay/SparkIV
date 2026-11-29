/**********************************************************************\

 RageLib - SparkIV
 GTA VI script programs (.zscript): header, bytecode walk and disassembly.

 A .zscript member is an RSC9 resource whose system section is the program:
 the code pointer is at +0xE8 (system base 0x50000000) and the code length at
 +0xF8. The code is a flat run of instructions (see ScriptCodecVI); functions
 follow each other, each ending with RETURN.

 Native names: the hash is read from the game executable (ScriptCodecVI); a
 name comes from the list SparkIV ships (Data\GTAVI.natives.json, namespace ->
 { "0xHASH": { "name": .., "confidence": .., "comment": .. } }), overridden by a
 natives.json in %LOCALAPPDATA%\SparkIV or next to the executable; else _0x<HASH>.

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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using RageLib.Common;

namespace RageLib.GtaVI.Scripting
{
  /// <summary>One decoded instruction.</summary>
  public sealed class InstructionVI
  {
    public int Offset;
    public int Opcode;
    public int Length;
    /// <summary>Decoded operand bytes (Length - 2).</summary>
    public byte[] Operands;
  }

  /// <summary>A GTA VI script program (the system section of a .zscript resource).</summary>
  public sealed class ScriptProgramVI
  {
    public const ulong SystemBase = 0x50000000;

    public byte[] SystemData { get; private set; }
    public int CodeOffset { get; private set; }
    public int CodeLength { get; private set; }

    /// <summary>Program id (+0x114); imports name programs by it.</summary>
    public uint ProgramId { get; private set; }

    /// <summary>
    /// Imported programs (+0x140 count, +0x148 table of 0x18-byte entries): index 0 is
    /// the program itself; each entry gives the program id and the global type id
    /// range [TypeBase, TypeLimit) its type table occupies.
    /// </summary>
    public List<(uint Id, uint TypeBase, uint TypeLimit)> Imports { get; } = new List<(uint, uint, uint)>();

    public static ScriptProgramVI FromSystem(byte[] system)
    {
      if (system == null || system.Length < 0x100)
        throw new InvalidDataException("The script resource is too short.");
      ulong code = BinaryPrimitives.ReadUInt64LittleEndian(system.AsSpan(0xE8));
      uint length = BinaryPrimitives.ReadUInt32LittleEndian(system.AsSpan(0xF8));
      if (code < SystemBase || code - SystemBase >= (ulong)system.Length || code - SystemBase + length > (ulong)system.Length || length == 0)
        throw new InvalidDataException("The script resource has no valid code section.");
      var p = new ScriptProgramVI { SystemData = system, CodeOffset = (int)(code - SystemBase), CodeLength = (int)length };
      if (system.Length >= 0x150)
      {
        p.ProgramId = BinaryPrimitives.ReadUInt32LittleEndian(system.AsSpan(0x114));
        uint n = BinaryPrimitives.ReadUInt32LittleEndian(system.AsSpan(0x140));
        ulong t = BinaryPrimitives.ReadUInt64LittleEndian(system.AsSpan(0x148));
        if (n > 0 && n < 256 && t >= SystemBase && t - SystemBase + n * 0x18UL <= (ulong)system.Length)
          for (int i = 0; i < n; i++)
          {
            int o = (int)(t - SystemBase) + i * 0x18;
            p.Imports.Add((BinaryPrimitives.ReadUInt32LittleEndian(system.AsSpan(o)),
                           BinaryPrimitives.ReadUInt32LittleEndian(system.AsSpan(o + 0x10)),
                           BinaryPrimitives.ReadUInt32LittleEndian(system.AsSpan(o + 0x14))));
          }
      }
      return p;
    }
  }

  /// <summary>Walks and prints GTA VI script bytecode.</summary>
  public static class ScriptDisassemblerVI
  {
    /// <summary>
    /// Decodes every instruction. Stops at the first opcode that is out of range or
    /// whose length is unknown (<paramref name="error"/> then says where).
    /// </summary>
    public static List<InstructionVI> Decode(ScriptProgramVI program, ScriptCodecVI codec, out string error)
    {
      error = null;
      var list = new List<InstructionVI>(program.CodeLength / 3);
      byte[] s = program.SystemData;
      int start = program.CodeOffset, end = program.CodeOffset + program.CodeLength;
      int p = start;
      while (p < end)
      {
        if (p + 2 > end) { error = $"truncated instruction at {p - start:X6}"; break; }
        int op = codec.DecodeOpcode(s[p], s[p + 1]);
        if (op >= OpcodesVI.Count) { error = $"invalid opcode {op} at {p - start:X6}"; break; }
        int len = OpcodesVI.Length[op];
        if (len == 0) { error = $"opcode {op} of unknown length at {p - start:X6}"; break; }
        if (p + len > end) { error = $"instruction runs past the code end at {p - start:X6}"; break; }
        var ops = new byte[len - 2];
        for (int i = 0; i < ops.Length; i++) ops[i] = codec.DecodeOperand(i, s[p + 2 + i]);
        list.Add(new InstructionVI { Offset = p - start, Opcode = op, Length = len, Operands = ops });
        p += len;
      }
      return list;
    }

    // ── native names ───────────────────────────────────────────────────

    private static readonly object NamesLock = new object();
    private static string _namesFor;
    private static Dictionary<ulong, string> _names;

    /// <summary>Native names: the list shipped with SparkIV (Data\GTAVI.natives.json, from
    /// data/names/gtavi/natives.json), overridden entry by entry by a natives.json in %LOCALAPPDATA%\SparkIV and
    /// then by one next to the executable.</summary>
    public static Dictionary<ulong, string> NativeNames(string exePath)
    {
      lock (NamesLock)
      {
        if (_names != null && _namesFor == exePath) return _names;
        var names = new Dictionary<ulong, string>();
        var uncertain = new Dictionary<string, NameConfidence>(StringComparer.Ordinal);
        // every file is read; a later one replaces the names of the hashes it names
        foreach (var file in new[]
        {
          Path.Combine(AppContext.BaseDirectory, "Data", "GTAVI.natives.json"),
          Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SparkIV", "natives.json"),
          exePath == null ? null : Path.Combine(Path.GetDirectoryName(exePath) ?? "", "natives.json"),
        })
        {
          if (file == null || !System.IO.File.Exists(file)) continue;
          try
          {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllBytes(file));
            foreach (var ns in doc.RootElement.EnumerateObject())
            {
              if (ns.Value.ValueKind != JsonValueKind.Object) continue;
              foreach (var n in ns.Value.EnumerateObject())
              {
                string key = n.Name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? n.Name.Substring(2) : n.Name;
                if (!ulong.TryParse(key, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong h)) continue;
                if (n.Value.ValueKind == JsonValueKind.Object && n.Value.TryGetProperty("name", out var nm) &&
                    nm.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(nm.GetString()) && !nm.GetString().StartsWith("_0x"))
                {
                  string full = ns.Name == "UNKNOWN" ? nm.GetString() : ns.Name + "::" + nm.GetString();
                  // optional "confidence": "likely" / "guess" for names derived from behaviour or matching; the
                  // name stays plain, the UI may mark it (UncertainNativeNames)
                  var level = NameConfidence.Sure;
                  if (n.Value.TryGetProperty("confidence", out var cf) && cf.ValueKind == JsonValueKind.String)
                    level = cf.GetString() switch { "guess" => NameConfidence.Guess, "likely" => NameConfidence.Likely, _ => NameConfidence.Sure };
                  if (level != NameConfidence.Sure) uncertain[nm.GetString()] = level;
                  else uncertain.Remove(nm.GetString());
                  names[h] = full;
                }
              }
            }
          }
          catch (Exception) { /* a broken names file only costs the names */ }
        }
        _names = names;
        _uncertainNatives = uncertain;
        _namesFor = exePath;
        return names;
      }
    }

    private static Dictionary<string, NameConfidence> _uncertainNatives = new Dictionary<string, NameConfidence>();

    /// <summary>The native names (without namespace) that are only likely or guessed, as loaded by the last
    /// <see cref="NativeNames"/> call.</summary>
    public static IReadOnlyDictionary<string, NameConfidence> UncertainNativeNames
    {
      get { lock (NamesLock) return _uncertainNatives; }
    }

    public static string NativeName(ScriptCodecVI codec, uint rva, Dictionary<ulong, string> names)
    {
      ulong? h = codec.NativeHash(rva);
      if (h == null) return $"native@{rva:X8}";
      return names != null && names.TryGetValue(h.Value, out var n) ? n : $"_0x{h.Value:X16}";
    }

    // ── text output ─────────────────────────────────────────────────────

    private static string FormatOperands(InstructionVI ins)
    {
      string fmt = ins.Opcode < OpcodesVI.Operands.Length ? OpcodesVI.Operands[ins.Opcode] : "";
      var sb = new StringBuilder();
      int at = 0;
      for (int k = 0; k + 1 < fmt.Length && at < ins.Operands.Length; k += 2)
      {
        bool signed = fmt[k] == 's';
        int size = fmt[k + 1] - '0';
        if (at + size > ins.Operands.Length) break;
        long v = size switch
        {
          1 => signed ? (sbyte)ins.Operands[at] : ins.Operands[at],
          2 => signed ? BinaryPrimitives.ReadInt16LittleEndian(ins.Operands.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(ins.Operands.AsSpan(at)),
          _ => signed ? BinaryPrimitives.ReadInt32LittleEndian(ins.Operands.AsSpan(at)) : BinaryPrimitives.ReadUInt32LittleEndian(ins.Operands.AsSpan(at)),
        };
        if (sb.Length > 0) sb.Append(", ");
        sb.Append(signed ? v.ToString(CultureInfo.InvariantCulture) : (v < 10 ? v.ToString(CultureInfo.InvariantCulture) : "0x" + v.ToString("X", CultureInfo.InvariantCulture)));
        at += size;
      }
      for (; at < ins.Operands.Length; at++)
      {
        if (sb.Length > 0) sb.Append(", ");
        sb.Append("0x").Append(ins.Operands[at].ToString("X2", CultureInfo.InvariantCulture));
      }
      return sb.ToString();
    }

    /// <summary>Full disassembly: functions (split at ENTER), labels, jump/call targets, natives by name or hash.</summary>
    public static string Disassemble(ScriptProgramVI program, ScriptCodecVI codec)
    {
      var list = Decode(program, codec, out string error);
      var names = NativeNames(codec.ExecutablePath);
      var funcs = ScriptDecompilerVI.Functions(program, list, ScriptTypesVI.Read(program, codec.ExecutablePath));
      var funcAt = funcs.ToDictionary(f => f.Offset);
      var funcStart = new HashSet<int>(funcs.Select(f => f.First));
      var targets = new HashSet<int>();
      foreach (var ins in list)
      {
        int t = ScriptDecompilerVI.JumpTarget(ins);
        if (t >= 0) targets.Add(t);
        if (OpcodesVI.Spec[ins.Opcode].Kind == OpKindVI.Switch)
          foreach (var c in ScriptDecompilerVI.SwitchCases(program, ins)) targets.Add(c.target);
      }
      var sb = new StringBuilder(list.Count * 44);
      sb.Append("// GTA VI script: ").Append(list.Count).Append(" instructions, ").Append(funcs.Count)
        .Append(" functions, code ").Append(program.CodeLength.ToString("X", CultureInfo.InvariantCulture)).Append("h bytes\n");
      sb.Append("// decoded with the constants of ").Append(Path.GetFileName(codec.ExecutablePath)).Append('\n');
      if (error != null) sb.Append("// DECODING STOPPED: ").Append(error).Append('\n');
      sb.Append('\n');
      int fn = 0;
      for (int idx = 0; idx < list.Count; idx++)
      {
        var ins = list[idx];
        if (funcStart.Contains(idx))
        {
          var f = funcs[fn++];
          if (idx > 0) sb.Append('\n');
          sb.Append(f.Name).Append(":  // ").Append(ins.Offset.ToString("X6", CultureInfo.InvariantCulture))
            .Append(", ").Append(f.Args).Append(" args, ").Append(f.Returns).Append(" returns\n");
        }
        else if (targets.Contains(ins.Offset))
          sb.Append(" L_").Append(ins.Offset.ToString("X6", CultureInfo.InvariantCulture)).Append(":\n");
        sb.Append("  ").Append(ins.Offset.ToString("X6", CultureInfo.InvariantCulture)).Append("  ");
        string mnem = OpcodesVI.Name(ins.Opcode);
        sb.Append(mnem.PadRight(18)).Append(' ');
        var kind = OpcodesVI.Spec[ins.Opcode].Kind;
        if (ins.Opcode == OpcodesVI.Native && ins.Operands.Length >= 6)
        {
          uint rva = BinaryPrimitives.ReadUInt32LittleEndian(ins.Operands);
          sb.Append(NativeName(codec, rva, names)).Append("  // args ").Append(ins.Operands[4]).Append(", returns ").Append(ins.Operands[5]);
        }
        else if (kind == OpKindVI.Jump || kind == OpKindVI.JumpIf || kind == OpKindVI.JumpCmp)
        {
          sb.Append("L_").Append(ScriptDecompilerVI.JumpTarget(ins).ToString("X6", CultureInfo.InvariantCulture));
        }
        else if (kind == OpKindVI.Call)
        {
          int target = ins.Opcode == 133 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(ins.Operands.AsSpan(1)) : BinaryPrimitives.ReadUInt16LittleEndian(ins.Operands.AsSpan(1));
          sb.Append(ins.Operands[0] == 0 && funcAt.TryGetValue(target, out var callee) ? callee.Name : FormatOperands(ins));
        }
        else if (kind == OpKindVI.Switch)
        {
          var cases = ScriptDecompilerVI.SwitchCases(program, ins);
          sb.Append(cases.Count).Append(" cases: ").Append(string.Join(", ", cases.Take(16).Select(c => c.value + "->L_" + c.target.ToString("X6", CultureInfo.InvariantCulture))))
            .Append(cases.Count > 16 ? ", ..." : "");
        }
        else
        {
          sb.Append(FormatOperands(ins));
        }
        sb.Append('\n');
      }
      return sb.ToString();
    }

    /// <summary>The natives the program calls, with call counts.</summary>
    public static string NativesReport(ScriptProgramVI program, ScriptCodecVI codec)
    {
      var list = Decode(program, codec, out string error);
      var names = NativeNames(codec.ExecutablePath);
      var calls = new Dictionary<uint, (int count, byte args, byte rets)>();
      foreach (var ins in list)
      {
        if (ins.Opcode != OpcodesVI.Native || ins.Operands.Length < 6) continue;
        uint rva = BinaryPrimitives.ReadUInt32LittleEndian(ins.Operands);
        calls[rva] = calls.TryGetValue(rva, out var c) ? (c.count + 1, c.args, c.rets) : (1, ins.Operands[4], ins.Operands[5]);
      }
      var sb = new StringBuilder();
      sb.Append("// ").Append(calls.Count).Append(" natives, ").Append(calls.Values.Sum(c => c.count)).Append(" calls\n");
      if (error != null) sb.Append("// DECODING STOPPED: ").Append(error).Append('\n');
      sb.Append("// hash                name                                    args rets calls  handler RVA\n");
      foreach (var kv in calls.OrderByDescending(k => k.Value.count))
      {
        ulong? h = codec.NativeHash(kv.Key);
        string hs = h == null ? "?".PadRight(18) : "0x" + h.Value.ToString("X16", CultureInfo.InvariantCulture);
        string nm = NativeName(codec, kv.Key, names);
        sb.Append(hs).Append("  ").Append(nm.PadRight(40)).Append(' ')
          .Append(kv.Value.args.ToString(CultureInfo.InvariantCulture).PadLeft(4)).Append(' ')
          .Append(kv.Value.rets.ToString(CultureInfo.InvariantCulture).PadLeft(4)).Append(' ')
          .Append(kv.Value.count.ToString(CultureInfo.InvariantCulture).PadLeft(5)).Append("  ")
          .Append(kv.Key.ToString("X8", CultureInfo.InvariantCulture)).Append('\n');
      }
      return sb.ToString();
    }

    /// <summary>Header facts and opcode statistics.</summary>
    public static string Summary(ScriptProgramVI program, ScriptCodecVI codec)
    {
      var list = Decode(program, codec, out string error);
      var sb = new StringBuilder();
      sb.Append("GTA VI script program\n");
      sb.Append("  system section : ").Append(program.SystemData.Length.ToString("X", CultureInfo.InvariantCulture)).Append("h bytes\n");
      sb.Append("  code           : +").Append(program.CodeOffset.ToString("X", CultureInfo.InvariantCulture)).Append("h, ")
        .Append(program.CodeLength.ToString("X", CultureInfo.InvariantCulture)).Append("h bytes\n");
      sb.Append("  instructions   : ").Append(list.Count).Append(error == null ? " (whole code decoded)" : " (stopped: " + error + ")").Append('\n');
      sb.Append("  functions      : ").Append(ScriptDecompilerVI.Functions(program, list, ScriptTypesVI.Read(program, codec.ExecutablePath)).Count).Append('\n');
      sb.Append("\nDecoding (read from ").Append(Path.GetFileName(codec.ExecutablePath)).Append("):\n");
      sb.Append("  opcode   = word * ").Append(codec.OpcodeMultiplier.ToString("X4", CultureInfo.InvariantCulture)).Append("h mod 10000h\n");
      sb.Append("  operand  = (byte ^ K[i]) * ").Append(codec.OperandMultiplier.ToString("X2", CultureInfo.InvariantCulture))
        .Append("h mod 100h, K = ").Append(BitConverter.ToString(codec.OperandKey).Replace("-", " "))
        .Append(" (bytes 8..15: ").Append(BitConverter.ToString(codec.OperandKey2).Replace("-", " ")).Append(")\n");
      sb.Append("\nMost used opcodes:\n");
      foreach (var g in list.GroupBy(i => i.Opcode).OrderByDescending(g => g.Count()).Take(40))
        sb.Append("  ").Append(OpcodesVI.Name(g.Key).PadRight(10)).Append(' ').Append(g.Count().ToString(CultureInfo.InvariantCulture).PadLeft(7))
          .Append("  len ").Append(OpcodesVI.Length[g.Key]).Append("  ").Append(OpcodesVI.Operands[g.Key]).Append('\n');
      return sb.ToString();
    }
  }
}
