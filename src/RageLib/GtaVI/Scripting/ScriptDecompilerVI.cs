/**********************************************************************\

 RageLib - SparkIV
 GTA VI script decompiler: bytecode -> structured pseudo-code.

 Pipeline per program:
   1. decode all instructions (ScriptDisassemblerVI.Decode) and split them
      into functions at ENTER;
   2. stack-effect inference: a few opcodes have effects that depend on data
      outside the script (virtual-call return sizes, engine type sizes); they
      become unknowns of a linear system built from the rule that the operand
      stack must agree wherever control flow merges and must hold exactly the
      return values at RETURN; solved by voting over all functions;
   3. per function: symbolic stack execution -> statements, conditional and
      unconditional gotos (values live across blocks go through s0, s1, ...);
   4. structuring: if / if-else / while / do-while / break / continue.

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
using System.Linq;
using System.Text;

#nullable enable

namespace RageLib.GtaVI.Scripting
{
  /// <summary>One function of a GTA VI script program.</summary>
  public sealed class FunctionVI
  {
    public int Index;
    /// <summary>First instruction (index into the program's instruction list).</summary>
    public int First;
    /// <summary>One past the last instruction.</summary>
    public int End;
    public int Offset;
    public int Args;
    public int Returns;
    public string Name = "";
    /// <summary>The method this function implements (from the type table), if known.</summary>
    public ScriptMethodVI? Method;
    public ScriptTypesVI? Types;
  }

  /// <summary>An imported program, decoded on demand.</summary>
  public sealed class LinkedProgramVI
  {
    public string Name = "";
    public ScriptProgramVI Program = null!;
    public List<InstructionVI> List = null!;
    public List<FunctionVI> Functions = null!;
    public Dictionary<int, FunctionVI> FunctionAt = null!;
    public ScriptTypesVI Types = null!;
  }

  /// <summary>
  /// Resolves a program's imports (libraries such as "shared", "native", "scriptbase")
  /// through a loader that finds a program by id.
  /// </summary>
  public sealed class ScriptLinkerVI
  {
    private readonly ScriptProgramVI _program;
    private readonly ScriptCodecVI _codec;
    private readonly Func<uint, (ScriptProgramVI program, string name)?>? _load;
    private readonly Dictionary<int, LinkedProgramVI?> _imports = new Dictionary<int, LinkedProgramVI?>();
    /// <summary>Decoded libraries, shared by all scripts that import the same program object.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScriptProgramVI, LinkedProgramVI> Cache =
      new System.Runtime.CompilerServices.ConditionalWeakTable<ScriptProgramVI, LinkedProgramVI>();

    public ScriptLinkerVI(ScriptProgramVI program, ScriptCodecVI codec, Func<uint, (ScriptProgramVI, string)?>? load)
    {
      _program = program; _codec = codec; _load = load;
    }

    /// <summary>Import <paramref name="index"/> (1..), or null when it cannot be loaded.</summary>
    public LinkedProgramVI? Import(int index)
    {
      if (index <= 0 || index >= _program.Imports.Count || _load == null) return null;
      if (_imports.TryGetValue(index, out var have)) return have;
      LinkedProgramVI? r = null;
      try
      {
        var got = _load(_program.Imports[index].Id);
        if (got != null && Cache.TryGetValue(got.Value.program, out var cached)) r = cached;
        else if (got != null)
        {
          var p = got.Value.program;
          var list = ScriptDisassemblerVI.Decode(p, _codec, out _);
          var types = ScriptTypesVI.Read(p, _codec.ExecutablePath);
          var funcs = ScriptDecompilerVI.Functions(p, list, types);
          r = new LinkedProgramVI { Name = got.Value.name, Program = p, List = list, Functions = funcs, Types = types,
                                    FunctionAt = funcs.GroupBy(f => f.Offset).ToDictionary(g => g.Key, g => g.First()) };
          Cache.AddOrUpdate(p, r);
        }
      }
      catch (Exception) { r = null; }
      _imports[index] = r;
      return r;
    }

    /// <summary>Type table and local index of a global type id that belongs to an import.</summary>
    public (ScriptTypesVI, uint)? ResolveType(uint id)
    {
      for (int i = 1; i < _program.Imports.Count; i++)
      {
        var (_, b, l) = _program.Imports[i];
        if (id >= b && id < l)
        {
          var li = Import(i);
          return li == null ? null : (li.Types, id - b);
        }
      }
      return null;
    }
  }

  /// <summary>Decompiles GTA VI script bytecode to pseudo-code.</summary>
  public static class ScriptDecompilerVI
  {
    /// <param name="load">Optional: finds an imported program by id (with a display name).</param>
    public static string Decompile(ScriptProgramVI program, ScriptCodecVI codec, Func<uint, (ScriptProgramVI, string)?>? load = null)
    {
      var d = new Decompiler(program, codec, new ScriptLinkerVI(program, codec, load));
      return d.Run();
    }

    /// <summary>
    /// For tests and comparisons (tools/DecompilerCheck): runs the text passes (jumps to if/else and loops, merged
    /// values, temporaries) on the text of one function as the decompiler writes it before those passes.
    /// </summary>
    public static string RunTextPasses(string functionText) => FunctionWriter.RunTextPasses(functionText);

    /// <summary>For comparisons: turns the control-flow text passes off (also SPARKIV_NO_GOTO_PASSES=1).</summary>
    public static bool ControlFlowPassesOff
    {
      get => FunctionWriter.NoGotoPasses;
      set => FunctionWriter.NoGotoPasses = value;
    }

    /// <summary>For tools/DecompilerCheck: called for every slot taken from an empty stack ("?" in the text).</summary>
    public static Action<string>? UnderflowProbe
    {
      get => FunctionWriter.UnderflowProbe;
      set => FunctionWriter.UnderflowProbe = value;
    }

    /// <summary>For comparisons: turns the merged-value passes off (also SPARKIV_NO_VALUE_PASSES=1).</summary>
    public static bool ValuePassesOff
    {
      get => FunctionWriter.NoChoicePasses;
      set => FunctionWriter.NoChoicePasses = value;
    }

    /// <summary>
    /// Functions of a program: split at ENTER, direct call targets and method
    /// implementations from the type table; methods are named Type::Method.
    /// </summary>
    public static List<FunctionVI> Functions(ScriptProgramVI program, List<InstructionVI> list, ScriptTypesVI types)
    {
      // only method entries that point at an ENTER are implementations (other entries carry other data there)
      var enters = new HashSet<int>(list.Where(i => OpcodesVI.Spec[i.Opcode].Kind == OpKindVI.Enter).Select(i => i.Offset));
      var impl = types.Implementations(program.CodeLength).Where(kv => enters.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
      // functions reached through vtables (story scripts usually carry no method tables of their own)
      var virt = types.VirtualImplementations(program.CodeLength).Where(kv => enters.Contains(kv.Key) && !impl.ContainsKey(kv.Key))
                      .ToDictionary(kv => kv.Key, kv => kv.Value);
      var funcs = Functions(list, impl.Keys.Concat(virt.Keys).ToList());
      var used = new HashSet<string>(StringComparer.Ordinal);
      foreach (var f in funcs)
      {
        if (impl.ContainsKey(f.Offset) || !virt.TryGetValue(f.Offset, out var vm)) continue;
        string tn = types.TypeName((uint)vm.type.Id);
        string n = tn + "::" + (vm.method != null ? types.MethodDisplay(vm.method) : "v" + vm.slot.ToString(CultureInfo.InvariantCulture));
        string u = n;
        for (int k = 2; !used.Add(u); k++) u = n + "_" + k;
        f.Name = u;
        if (vm.method != null) { f.Method = vm.method; f.Types = types; }
      }
      foreach (var f in funcs)
      {
        if (!impl.TryGetValue(f.Offset, out var tm)) continue;
        // constructors read like C#: T::T (instance), static T::T (type initializer)
        string tn = types.TypeName((uint)tm.type.Id);
        string mn = types.MethodDisplay(tm.method);
        string shortName = tn.Contains('.') ? tn.Substring(tn.LastIndexOf('.') + 1) : tn;
        string n = mn == ".ctor" ? tn + "::" + shortName : mn == ".cctor" ? "static " + tn + "::" + shortName : tn + "::" + mn;
        string u = n;
        for (int k = 2; !used.Add(u); k++) u = n + "_" + k;
        f.Name = u;
        f.Method = tm.method;
        f.Types = types;
      }
      return funcs;
    }

    /// <summary>Functions (split at ENTER, call targets and <paramref name="extraStarts"/>) of a decoded instruction list.</summary>
    public static List<FunctionVI> Functions(List<InstructionVI> list, ICollection<int>? extraStarts = null)
    {
      // functions start at ENTER and at every direct call target
      var callTargets = new HashSet<int>();
      if (extraStarts != null) callTargets.UnionWith(extraStarts);
      foreach (var ins in list)
      {
        var kind = OpcodesVI.Spec[ins.Opcode].Kind;
        if (kind == OpKindVI.Call && Op.U8(ins, 0) == 0)
          callTargets.Add(ins.Opcode == 133 ? Op.S32(ins, 1) : Op.U16(ins, 1));
        else if (kind == OpKindVI.FuncRef && Op.U8(ins, 0) == 0)
          callTargets.Add(Op.S32(ins, 1));   // delegate targets are functions too
      }
      var funcs = new List<FunctionVI>();
      for (int i = 0; i < list.Count; i++)
      {
        var k = OpcodesVI.Spec[list[i].Opcode].Kind;
        if (k != OpKindVI.Enter && i != 0 && !callTargets.Contains(list[i].Offset)) continue;
        if (funcs.Count > 0) funcs[^1].End = i;
        var ins = list[i];
        int args = 0;
        if (k == OpKindVI.Enter)
          args = ins.Opcode == 398 ? Op.U8(ins, 0) : Op.U8(ins, 0) >> 4;
        funcs.Add(new FunctionVI { Index = funcs.Count, First = i, Offset = ins.Offset, Args = args, Name = "func_" + funcs.Count });
      }
      if (funcs.Count > 0) funcs[^1].End = list.Count;
      foreach (var f in funcs)
      {
        int ret = 0;
        for (int i = f.First; i < f.End; i++)
          if (OpcodesVI.Spec[list[i].Opcode].Kind == OpKindVI.Return)
            ret = Math.Max(ret, list[i].Opcode == 146 ? Op.U8(list[i], 0) : (int)OpcodesVI.Spec[list[i].Opcode].Index);
        f.Returns = ret;
      }
      return funcs;
    }

    /// <summary>Jump target (code offset) of a jump instruction, or -1.</summary>
    public static int JumpTarget(InstructionVI ins)
    {
      var s = OpcodesVI.Spec[ins.Opcode];
      if (s.Kind != OpKindVI.Jump && s.Kind != OpKindVI.JumpIf && s.Kind != OpKindVI.JumpCmp) return -1;
      int rel = s.Wide switch { 4 => Op.S32(ins, 0), -1 => (sbyte)Op.U8(ins, 0), _ => Op.U8(ins, 0) };
      return ins.Offset + 2 + rel;
    }

    /// <summary>Switch cases (value, target offset) read from the program's data section.</summary>
    public static List<(int value, int target)> SwitchCases(ScriptProgramVI program, InstructionVI ins)
    {
      var cases = new List<(int, int)>();
      byte[] s = program.SystemData;
      if (s.Length < 0x100) return cases;
      ulong dataPtr = BinaryPrimitives.ReadUInt64LittleEndian(s.AsSpan(0xF0));
      if (dataPtr < ScriptProgramVI.SystemBase || dataPtr - ScriptProgramVI.SystemBase >= (ulong)s.Length) return cases;
      long table = (long)(dataPtr - ScriptProgramVI.SystemBase) + Op.U32(ins, 4);
      uint count = Op.U32(ins, 0);
      if (count > 0x10000) return cases;
      for (int i = 0; i < count; i++)
      {
        long at = table + i * 4L;
        if (at < 0 || at + 4 > s.Length) break;
        cases.Add((i, ins.Offset + 2 + BinaryPrimitives.ReadInt32LittleEndian(s.AsSpan((int)at))));
      }
      return cases;
    }
  }

  /// <summary>Operand access helpers.</summary>
  internal static class Op
  {
    public static int U8(InstructionVI i, int at) => at < i.Operands.Length ? i.Operands[at] : 0;
    public static int U16(InstructionVI i, int at) => at + 2 <= i.Operands.Length ? BinaryPrimitives.ReadUInt16LittleEndian(i.Operands.AsSpan(at)) : 0;
    public static uint U32(InstructionVI i, int at) => at + 4 <= i.Operands.Length ? BinaryPrimitives.ReadUInt32LittleEndian(i.Operands.AsSpan(at)) : 0;
    public static int S32(InstructionVI i, int at) => (int)U32(i, at);
    public static ulong U64(InstructionVI i, int at) => at + 8 <= i.Operands.Length ? BinaryPrimitives.ReadUInt64LittleEndian(i.Operands.AsSpan(at)) : 0;
    public static int W(InstructionVI i, int at, int wide) => wide switch { 2 => U16(i, at), 4 => S32(i, at), _ => U8(i, at) };
    public static int Slots(int bytes) => (bytes + 7) / 8;
  }

  /// <summary>A linear form c + sum(coef * var) over unknown stack effects.</summary>
  internal sealed class Lin
  {
    public int C;
    public readonly SortedDictionary<string, int> V = new SortedDictionary<string, int>(StringComparer.Ordinal);

    public Lin Clone() { var l = new Lin { C = C }; foreach (var kv in V) l.V[kv.Key] = kv.Value; return l; }
    public void AddVar(string k, int coef) { V[k] = (V.TryGetValue(k, out int c) ? c : 0) + coef; if (V[k] == 0) V.Remove(k); }
    public Lin Minus(Lin o)
    {
      var r = Clone(); r.C -= o.C;
      foreach (var kv in o.V) r.AddVar(kv.Key, -kv.Value);
      return r;
    }
    public bool IsZero => C == 0 && V.Count == 0;
  }

  internal sealed class Decompiler
  {
    private readonly ScriptProgramVI _program;
    private readonly ScriptCodecVI _codec;
    private List<InstructionVI> _list = new List<InstructionVI>();
    private readonly Dictionary<int, int> _indexOf = new Dictionary<int, int>();
    private List<FunctionVI> _funcs = new List<FunctionVI>();
    private ScriptTypesVI _types = null!;
    internal ScriptTypesVI Types => _types;
    private readonly Dictionary<int, FunctionVI> _funcAt = new Dictionary<int, FunctionVI>();
    private readonly Dictionary<string, int> _solved = new Dictionary<string, int>(StringComparer.Ordinal);
    private Dictionary<ulong, string> _names = new Dictionary<ulong, string>();
    private readonly Dictionary<int, List<(int value, int target)>> _switches = new Dictionary<int, List<(int, int)>>();

    private readonly ScriptLinkerVI _link;
    internal ScriptLinkerVI Link => _link;

    public Decompiler(ScriptProgramVI program, ScriptCodecVI codec, ScriptLinkerVI link)
    {
      _program = program;
      _codec = codec;
      _link = link;
    }

    public string Run()
    {
      _list = ScriptDisassemblerVI.Decode(_program, _codec, out string error);
      for (int i = 0; i < _list.Count; i++) _indexOf[_list[i].Offset] = i;
      _types = ScriptTypesVI.Read(_program, _codec.ExecutablePath);
      _types.External = id => _link.ResolveType(id);
      _funcs = ScriptDecompilerVI.Functions(_program, _list, _types);
      foreach (var f in _funcs) _funcAt[f.Offset] = f;
      _names = ScriptDisassemblerVI.NativeNames(_codec.ExecutablePath);
      foreach (var ins in _list)
        if (OpcodesVI.Spec[ins.Opcode].Kind == OpKindVI.Switch) _switches[ins.Offset] = ScriptDecompilerVI.SwitchCases(_program, ins);

      ArrayGroups();
      Infer();

      var sb = new StringBuilder(_list.Count * 24);
      sb.Append("// GTA VI script, decompiled by SparkIV: ").Append(_funcs.Count).Append(" functions, ")
        .Append(_list.Count).Append(" instructions\n");
      sb.Append("// arg<n> = function arguments, local<n> = locals, s<n> = values kept on the stack across branches,\n");
      sb.Append("// p->d_XX / q_ / b_ / w_ / v_ / m_ = 32-bit / 64-bit / 8-bit / 16-bit / vector / block field at byte offset XX;\n");
      sb.Append("// local2[6] = 6 consecutive slots from local2 (a struct value); v[k] = slot k of a multi-slot value;\n");
      sb.Append("// T_XXX = type by global type id; obj->T_XXX::mNN() = virtual call of method slot NN of interface/class T_XXX;\n");
      sb.Append("// globalB_XXX = global block B at offset XXX. The game has no names for types and methods (only ids and hashes).\n");
      if (error != null) sb.Append("// DECODING STOPPED: ").Append(error).Append('\n');
      var unresolved = _unknownKeys.Where(k => !_solved.ContainsKey(k)).ToList();
      if (unresolved.Count > 0)
        sb.Append("// ").Append(unresolved.Count).Append(" stack effects could not be inferred (assumed 0): ")
          .Append(string.Join(", ", unresolved.Take(12))).Append(unresolved.Count > 12 ? ", ..." : "").Append('\n');
      if (_vretByCode.Count > 0)
        sb.Append("// virtual call result slots, majority per method slot (inferred): ")
          .Append(string.Join(", ", _vretByCode.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value))).Append('\n');
      sb.Append('\n');
      foreach (var f in _funcs)
      {
        try
        {
          new FunctionWriter(this, f).Write(sb);
        }
        catch (Exception ex)
        {
          sb.Append("// ").Append(f.Name).Append(": decompilation failed (").Append(ex.Message).Append(")\n\n");
        }
      }
      return sb.ToString();
    }

    // ── stack effects ────────────────────────────────────────────────────

    private readonly HashSet<string> _unknownKeys = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// "a3" / "l5" for a push of an argument (never written in the function) or a local (written at most once);
    /// null for anything else.
    /// </summary>
    private static string? VarName(InstructionVI p, Dictionary<string, int> writes)
    {
      var sp = OpcodesVI.Spec[p.Opcode];
      if (sp.Kind is not (OpKindVI.PushArg or OpKindVI.PushLocal) || sp.Size == 16) return null;
      string v = (sp.Kind == OpKindVI.PushArg ? "a" : "l") + (sp.Index >= 0 ? (int)sp.Index : Op.W(p, 0, sp.Wide));
      int wn = writes.TryGetValue(v, out int c) ? c : 0;
      return wn <= (sp.Kind == OpKindVI.PushArg ? 0 : 1) ? v : null;
    }

    /// <summary>ARRAY_LOAD_N offset -> shared unknown of all loads from the same array variable in its function.</summary>
    private readonly Dictionary<int, string> _arrayKeys = new Dictionary<int, string>();

    /// <summary>
    /// ARRAY_LOAD_N carries no element size (generic code reads it from the array at run time), so each load is an
    /// unknown of the inference. A variable has one element type, though: the loads whose array comes straight from the
    /// same argument or local of a function get one unknown, and a load whose size shows (the next instruction stores
    /// three slots) settles the others. The array is the second slot from the top; it is traced back through the
    /// instructions with known effects of the same block.
    /// </summary>
    private void ArrayGroups()
    {
      foreach (var f in _funcs)
      {
        // how often each argument / local is written; a local written twice may be a reused slot of another variable
        // (another type), and one whose address is taken may be written through it: those are not grouped
        var writes = new Dictionary<string, int>(StringComparer.Ordinal);
        bool any = false;
        for (int i = f.First; i < f.End; i++)
        {
          var p = _list[i];
          var ps = OpcodesVI.Spec[p.Opcode];
          switch (ps.Kind)
          {
            case OpKindVI.ArrayLoadN: any = true; break;
            case OpKindVI.StoreArg: case OpKindVI.StoreLocal: case OpKindVI.StoreLocalKeep:
            {
              string k = (ps.Kind == OpKindVI.StoreArg ? "a" : "l") + (ps.Index >= 0 ? (int)ps.Index : Op.W(p, 0, ps.Wide));
              writes[k] = (writes.TryGetValue(k, out int n) ? n : 0) + 1;
              break;
            }
            case OpKindVI.StoreArgs: case OpKindVI.StoreLocals:
            {
              int start = Op.W(p, 0, ps.Wide), cnt = ps.Wide == 2 ? Op.U16(p, 2) : Op.U8(p, 1);
              for (int v = start; v < start + cnt; v++)
              {
                string k = (ps.Kind == OpKindVI.StoreArgs ? "a" : "l") + v;
                writes[k] = (writes.TryGetValue(k, out int n) ? n : 0) + 1;
              }
              break;
            }
            case OpKindVI.ArgAddr: case OpKindVI.LocalAddr:
              writes[(ps.Kind == OpKindVI.ArgAddr ? "a" : "l") + Op.W(p, 0, ps.Wide)] = 99;
              break;
          }
        }
        if (!any) continue;
        for (int i = f.First; i < f.End; i++)
        {
          var ins = _list[i];
          if (OpcodesVI.Spec[ins.Opcode].Kind != OpKindVI.ArrayLoadN) continue;
          int t = 1;   // 0 = index (top), 1 = array
          for (int k = i - 1; k >= f.First && k >= i - 40; k--)
          {
            var p = _list[k];
            var pk = OpcodesVI.Spec[p.Opcode].Kind;
            if (pk is OpKindVI.Jump or OpKindVI.JumpIf or OpKindVI.JumpCmp or OpKindVI.Switch or OpKindVI.Return) break;
            if (pk == OpKindVI.ArrayLoadN || !Effect(p, out int pop, out int push, out _)) break;
            if (t < push)
            {
              // produced here: an argument or local (written at most once), a field of one (this->items), a field of
              // this, or a static names the array; the field or static has one type too
              string? name = push == 1 ? VarName(p, writes) : null;
              if (name == null && push == 1 && pop == 1 && pk == OpKindVI.LoadField && k - 1 >= f.First)
              {
                var b = _list[k - 1];
                string? baseName = Effect(b, out int bp, out int bpush, out _) && bp == 0 && bpush == 1 ? VarName(b, writes) : null;
                if (baseName != null) name = baseName + "." + p.Opcode.ToString(CultureInfo.InvariantCulture) + ":" + Convert.ToHexString(p.Operands);
              }
              if (name == null && push == 1 && pop == 0 && pk is OpKindVI.ThisField or OpKindVI.StaticLoad && !writes.ContainsKey("a0"))
                name = p.Opcode.ToString(CultureInfo.InvariantCulture) + ":" + Convert.ToHexString(p.Operands);
              if (name != null) _arrayKeys[ins.Offset] = "387@" + f.Offset.ToString("X", CultureInfo.InvariantCulture) + ":" + name;
              break;
            }
            t = t - push + pop;
          }
        }
      }
    }


    /// <summary>
    /// Stack effect of an instruction. Returns false when it depends on an unknown
    /// (<paramref name="key"/>; <paramref name="pop"/> is the known part popped, the
    /// unknown is the net effect, or for virtual calls the number of returned slots).
    /// </summary>
    internal bool Effect(InstructionVI ins, out int pop, out int push, out string? key)
    {
      var s = OpcodesVI.Spec[ins.Opcode];
      pop = 0; push = 0; key = null;
      int w = s.Size == 16 ? 2 : 1;
      switch (s.Kind)
      {
        case OpKindVI.Nop: case OpKindVI.Enter: case OpKindVI.Jump: return true;
        case OpKindVI.PushArg: case OpKindVI.PushLocal: push = w; return true;
        case OpKindVI.PushArgs: case OpKindVI.PushLocals: push = s.Wide == 2 ? Op.U16(ins, 2) : Op.U8(ins, 1); return true;
        case OpKindVI.StoreArg: case OpKindVI.StoreLocal: pop = w; return true;
        case OpKindVI.StoreArgs: case OpKindVI.StoreLocals: pop = s.Wide == 2 ? Op.U16(ins, 2) : Op.U8(ins, 1); return true;
        case OpKindVI.ArgAddr: case OpKindVI.LocalAddr: push = 1; return true;
        case OpKindVI.StoreLocalKeep: pop = w; push = w; return true;
        case OpKindVI.Dup: pop = 1; push = 2; return true;
        case OpKindVI.DupN: pop = Op.U8(ins, 0); push = 2 * pop; return true;
        case OpKindVI.Pick: push = 1; return true;
        case OpKindVI.Drop: pop = 1; return true;
        case OpKindVI.DropN: pop = Op.U8(ins, 0); return true;
        case OpKindVI.LoadFieldN: pop = 1; push = Op.Slots(s.Wide == 2 ? Op.U16(ins, 2) : Op.U8(ins, 1)); return true;
        case OpKindVI.StoreFieldN: pop = 1 + Op.Slots(s.Wide == 2 ? Op.U16(ins, 2) : Op.U8(ins, 1)); return true;
        case OpKindVI.StoreFieldSlots: pop = 1 + Op.U8(ins, 1); return true;
        case OpKindVI.StackExtract: pop = Op.U8(ins, 0); push = w; return true;
        case OpKindVI.StackExtractN: pop = Op.U8(ins, 0); push = Op.Slots(Op.U8(ins, 2)); return true;
        case OpKindVI.DerefN: pop = 1; push = Op.Slots(Op.U16(ins, 0)); return true;
        case OpKindVI.JumpIf: case OpKindVI.Switch: pop = 1; return true;
        case OpKindVI.JumpCmp: pop = 2; return true;
        case OpKindVI.Return: pop = ins.Opcode == 146 ? Op.U8(ins, 0) : (int)s.Index; return true;
        case OpKindVI.IncVar: push = s.Post ? 1 : 0; return true;
        case OpKindVI.ArrayStoreN: pop = 2 + Op.U8(ins, 0); return true;
        case OpKindVI.GlobalLoadN: push = Op.Slots(Op.U16(ins, 5)); return true;
        case OpKindVI.StaticLoad: push = w; return true;
        case OpKindVI.StaticAddr: push = 1; return true;
        case OpKindVI.StaticStore: pop = w; return true;
        // short form: u8 program, u8 offset, u8 size; long form: u8 program, u32 offset, u16 size
        case OpKindVI.StaticLoadN: push = Op.Slots(s.Wide == 2 ? Op.U8(ins, 2) : Op.U16(ins, 5)); return true;
        case OpKindVI.StaticStoreN: pop = Op.Slots(s.Wide == 2 ? Op.U8(ins, 2) : Op.U16(ins, 5)); return true;
        case OpKindVI.GlobalStoreN: pop = Op.Slots(Op.U16(ins, 5)); return true;
        case OpKindVI.AllocTemp:
        {
          int n = s.Wide == 2 ? Op.U16(ins, 0) : Op.U8(ins, 0);
          int k = Math.Max(0, (s.Wide == 2 ? Op.U8(ins, 2) : Op.U8(ins, 1)) - 1);
          pop = k; push = n + 1 + k; return true;
        }
        case OpKindVI.Native: pop = Op.U8(ins, 4); push = Op.U8(ins, 5); return true;
        case OpKindVI.CallIndirect: pop = Op.U16(ins, 0); push = Op.U16(ins, 2); return true;
        case OpKindVI.Call:
        {
          int target = s.Wide == 4 ? Op.S32(ins, 1) : Op.U16(ins, 1);
          if (Op.U8(ins, 0) == 0 && _funcAt.TryGetValue(target, out var f)) { pop = f.Args; push = f.Returns; return true; }
          // call into an imported program (library)
          var lib = Op.U8(ins, 0) != 0 ? _link.Import(Op.U8(ins, 0)) : null;
          if (lib != null && lib.FunctionAt.TryGetValue(target, out var lf)) { pop = lf.Args; push = lf.Returns; return true; }
          key = "call:" + Op.U8(ins, 0) + ":" + target.ToString("X", CultureInfo.InvariantCulture);
          return false;
        }
        case OpKindVI.VCall:
        {
          pop = Op.U8(ins, 0);
          int codeAt = 1 + s.Wide;
          uint method = s.Wide == 4 ? Op.U32(ins, 1) : (uint)Op.W(ins, 1, s.Wide);
          // the type table gives the signature: void -> nothing, engine type (bool/int/float/string/object) -> 1 slot
          var sig = _types?.Method(method, Op.U8(ins, codeAt));
          if (sig != null && sig.ReturnsVoid) { push = 0; return true; }
          if (sig != null && ScriptTypesVI.IsOneSlotEngineType(sig.ReturnType)) { push = 1; return true; }
          // one signature per (method id, result code); the code alone is the fallback
          key = "vret:" + method.ToString("X", CultureInfo.InvariantCulture) + ":" + Op.U8(ins, codeAt).ToString("X2", CultureInfo.InvariantCulture);
          if (_solved.TryGetValue(key, out int r)) { push = Math.Max(0, r); key = null; return true; }
          return false;
        }
        case OpKindVI.ArrayLoadN:
          // loads from the same array variable of a function share one element size (ArrayGroups)
          key = _arrayKeys.TryGetValue(ins.Offset, out var group) ? group : "387@" + ins.Offset.ToString("X", CultureInfo.InvariantCulture);
          pop = 2;
          if (_solved.TryGetValue(key, out int an)) { push = Math.Max(0, an + 2); key = null; return true; }
          return false;
        case OpKindVI.TypeOp:
          pop = s.Pop; push = s.Push; return true;
        case OpKindVI.NewObject:
          pop = Math.Max(0, Op.U8(ins, 4) - 1); push = pop + 2; return true;
        case OpKindVI.Interop:
        case OpKindVI.InteropNew:
          if (EngineApiVI.Methods.TryGetValue(Op.U16(ins, 0), out var api))
          {
            if (s.Kind == OpKindVI.InteropNew) { pop = Math.Max(0, api.Args - 1); push = 1; return true; }
            pop = api.Args;
            if (api.Return == 0x80000013 || api.Return == ScriptTypesVI.Void) { push = 0; return true; }
            if (ScriptTypesVI.IsOneSlotEngineType(api.Return)) { push = 1; return true; }
            key = "iret:" + Op.U16(ins, 0).ToString("X4", CultureInfo.InvariantCulture);
            if (_solved.TryGetValue(key, out int ir)) { push = Math.Max(0, ir); key = null; return true; }
            return false;
          }
          goto case OpKindVI.Unknown;
        case OpKindVI.StoreTyped:
        case OpKindVI.Unbox:
        case OpKindVI.Unknown:
        {
          // static data of another program (families 90-98, 121-125, 426-433, 446-450, 501-502):
          // the effect depends on the opcode only; everything else: per operand set
          int op = ins.Opcode;
          bool perOp = (op >= 90 && op <= 98) || (op >= 121 && op <= 125) || (op >= 426 && op <= 433) || (op >= 446 && op <= 450) || op == 501 || op == 502;
          key = op.ToString(CultureInfo.InvariantCulture) + ":" + (perOp ? "*" : Convert.ToHexString(ins.Operands));
          if (_solved.TryGetValue(key, out int net)) { Split(s.Kind, net, out pop, out push); key = null; return true; }
          return false;
        }
        default:
          pop = s.Pop; push = s.Push; return true;
      }
    }

    /// <summary>Successor instruction indices (fallthrough and jump targets inside the function).</summary>
    internal IEnumerable<int> Successors(FunctionVI f, int i)
    {
      var ins = _list[i];
      var k = OpcodesVI.Spec[ins.Opcode].Kind;
      if (k == OpKindVI.Return) yield break;
      if (k == OpKindVI.Jump || k == OpKindVI.JumpIf || k == OpKindVI.JumpCmp)
      {
        int t = ScriptDecompilerVI.JumpTarget(ins);
        if (_indexOf.TryGetValue(t, out int ti) && ti >= f.First && ti < f.End) yield return ti;
        if (k == OpKindVI.Jump) yield break;
      }
      if (k == OpKindVI.Switch && _switches.TryGetValue(ins.Offset, out var cases))
        foreach (var c in cases)
          if (_indexOf.TryGetValue(c.target, out int ci) && ci >= f.First && ci < f.End) yield return ci;
      if (i + 1 < f.End) yield return i + 1;
    }

    // ── inference ───────────────────────────────────────────────────────

    private void Infer()
    {
      var constraints = new List<Lin>();
      var observations = new List<(string key, int value)>();
      var atLeastZero = new List<Lin>();
      var weights = new List<int>();
      foreach (var f in _funcs)
      {
        var depth = new Dictionary<int, Lin>();
        var work = new Stack<int>();
        depth[f.First] = new Lin();
        work.Push(f.First);
        int steps = 0;
        while (work.Count > 0 && steps++ < 2_000_000)
        {
          int i = work.Pop();
          var d = depth[i];
          var ins = _list[i];
          var after = d.Clone();
          bool known = Effect(ins, out int pop, out int push, out string? key);
          var kind = OpcodesVI.Spec[ins.Opcode].Kind;
          if (kind == OpKindVI.Return)
          {
            // RETURN_1 / RETURN_N need their values; a plain RETURN discards the stack, so "empty" is only likely
            var c = d.Clone(); c.C -= pop; constraints.Add(c); weights.Add(ins.Opcode == 144 ? 1 : 2);
            if (pop > 0 && d.V.Count > 0) { var q = d.Clone(); q.C -= pop; atLeastZero.Add(q); }
            continue;
          }
          // the stack never underflows: depth - pop >= 0 (only interesting when the depth has unknowns)
          if (pop > 0 && d.V.Count > 0) { var q = d.Clone(); q.C -= pop; atLeastZero.Add(q); }
          if (known) after.C += push - pop;
          else
          {
            _unknownKeys.Add(key!);
            bool retKey = kind == OpKindVI.VCall || key!.StartsWith("iret:", StringComparison.Ordinal);
            if (retKey) after.C -= pop;
            after.AddVar(key!, 1);
            // the next instruction often shows the size of the produced value
            if ((retKey || kind == OpKindVI.ArrayLoadN || kind == OpKindVI.Unbox) && i + 1 < f.End)
            {
              int c = Consumes(_list[i + 1]);
              if (c >= 0) observations.Add((key!, retKey ? c : kind == OpKindVI.Unbox ? c - 1 : c - pop));
            }
          }
          foreach (int n in Successors(f, i))
          {
            if (depth.TryGetValue(n, out var have))
            {
              var diff = have.Minus(after);
              if (!diff.IsZero) { constraints.Add(diff); weights.Add(2); }
            }
            else
            {
              depth[n] = after;
              work.Push(n);
            }
          }
        }
      }
      // solve by voting: constraints with one unknown left determine it
      for (int round = 0; round < 512; round++)
      {
        // bounds from "never underflows" with one open unknown
        var lower = new Dictionary<string, int>(StringComparer.Ordinal);
        var upper = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var q in atLeastZero)
        {
          int cst = q.C; string? only = null; int coef = 0; int open = 0;
          foreach (var kv in q.V)
          {
            if (_solved.TryGetValue(kv.Key, out int v)) cst += v * kv.Value;
            else { open++; only = kv.Key; coef = kv.Value; }
          }
          if (open != 1 || coef == 0) continue;
          if (coef > 0)
          {
            int lb = (int)Math.Ceiling(-cst / (double)coef);
            if (!lower.TryGetValue(only!, out int have) || lb > have) lower[only!] = lb;
          }
          else
          {
            int ub = (int)Math.Floor(cst / (double)-coef);
            if (!upper.TryGetValue(only!, out int have) || ub < have) upper[only!] = ub;
          }
        }
        bool Fits(string k, int v) => v >= MinValue(k) && (!lower.TryGetValue(k, out int lb) || v >= lb) && (!upper.TryGetValue(k, out int ub) || v <= ub);
        var votes = new Dictionary<string, Dictionary<int, int>>(StringComparer.Ordinal);
        for (int ci = 0; ci < constraints.Count; ci++)
        {
          var c = constraints[ci];
          int cst = c.C; string? only = null; int coef = 0; int open = 0;
          foreach (var kv in c.V)
          {
            if (_solved.TryGetValue(kv.Key, out int v)) cst += v * kv.Value;
            else { open++; only = kv.Key; coef = kv.Value; }
          }
          if (open != 1 || coef == 0 || cst % coef != 0) continue;
          int val = -cst / coef;
          if (!Fits(only!, val)) continue;
          if (!votes.TryGetValue(only!, out var vv)) votes[only!] = vv = new Dictionary<int, int>();
          vv[val] = (vv.TryGetValue(val, out int n) ? n : 0) + weights[ci];
        }
        foreach (var (k, v) in observations)
        {
          if (_solved.ContainsKey(k) || !Fits(k, v)) continue;
          if (!votes.TryGetValue(k, out var vv)) votes[k] = vv = new Dictionary<int, int>();
          vv[v] = (vv.TryGetValue(v, out int n) ? n : 0) + 1;
        }
        // a virtual call usually returns what other calls with the same result code return
        var codeVote = _solved.Where(kv => kv.Key.StartsWith("vret:", StringComparison.Ordinal))
          .GroupBy(kv => kv.Key.Substring(kv.Key.LastIndexOf(':') + 1))
          .ToDictionary(g => g.Key, g => g.GroupBy(kv => kv.Value).OrderByDescending(x => x.Count()).First().Key);
        foreach (var k in _unknownKeys)
        {
          if (!k.StartsWith("vret:", StringComparison.Ordinal) || _solved.ContainsKey(k)) continue;
          if (!codeVote.TryGetValue(k.Substring(k.LastIndexOf(':') + 1), out int cv) || !Fits(k, cv)) continue;
          if (!votes.TryGetValue(k, out var vv)) votes[k] = vv = new Dictionary<int, int>();
          vv[cv] = (vv.TryGetValue(cv, out int n) ? n : 0) + 1;
        }
        votes = votes.Where(kv => !_solved.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        if (votes.Count == 0)
        {
          // nothing decisive left: unknowns with a lower bound take it (smallest stack that never underflows)
          var bounded = lower.Where(kv => !_solved.ContainsKey(kv.Key) && Fits(kv.Key, kv.Value)).ToList();
          if (bounded.Count == 0) break;
          foreach (var kv in bounded) _solved[kv.Key] = kv.Value;
          continue;
        }
        // settle the clear cases first (they make more constraints single-unknown), the rest by plurality
        var assign = new List<(string key, int value)>();
        foreach (var kv in votes)
        {
          var ordered = kv.Value.OrderByDescending(x => x.Value).ThenBy(x => Math.Abs(x.Key)).ToList();
          int top = ordered[0].Value, second = ordered.Count > 1 ? ordered[1].Value : 0;
          if (top >= 2 && top >= 2 * second) assign.Add((kv.Key, ordered[0].Key));
        }
        if (assign.Count == 0)
          foreach (var kv in votes)
            assign.Add((kv.Key, kv.Value.OrderByDescending(x => x.Value).ThenBy(x => Math.Abs(x.Key)).First().Key));
        foreach (var (k, v) in assign) _solved[k] = v;
      }
      // unknowns still open with a lower bound from "the stack never underflows" take it (the rounds fall back to the
      // bounds only when no votes are left anywhere, which a large program may not reach)
      for (int pass = 0; pass < 8; pass++)
      {
        var lowerEnd = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var q in atLeastZero)
        {
          int cst = q.C; string? only = null; int coef = 0; int open = 0;
          foreach (var kv in q.V)
          {
            if (_solved.TryGetValue(kv.Key, out int v)) cst += v * kv.Value;
            else { open++; only = kv.Key; coef = kv.Value; }
          }
          if (open != 1 || coef <= 0) continue;
          int lb = (int)Math.Ceiling(-cst / (double)coef);
          if (lb > MinValue(only!) && (!lowerEnd.TryGetValue(only!, out int have) || lb > have)) lowerEnd[only!] = lb;
        }
        var add = lowerEnd.Where(kv => !_solved.ContainsKey(kv.Key) && !kv.Key.StartsWith("vret:", StringComparison.Ordinal)).ToList();
        if (add.Count == 0) break;
        foreach (var kv in add) _solved[kv.Key] = kv.Value;
      }
      // virtual calls never seen in a decisive context: majority of the same result code
      var byCode = _solved.Where(kv => kv.Key.StartsWith("vret:", StringComparison.Ordinal))
        .GroupBy(kv => kv.Key.Substring(kv.Key.LastIndexOf(':') + 1))
        .ToDictionary(g => g.Key, g => g.GroupBy(kv => kv.Value).OrderByDescending(x => x.Count()).First().Key);
      foreach (var k in _unknownKeys.Where(k => k.StartsWith("vret:", StringComparison.Ordinal) && !_solved.ContainsKey(k)).ToList())
        if (byCode.TryGetValue(k.Substring(k.LastIndexOf(':') + 1), out int v)) _solved[k] = v;
      _vretByCode = byCode;
    }

    private Dictionary<string, int> _vretByCode = new Dictionary<string, int>();

    /// <summary>Smallest sensible value of an unknown (results cannot have negative size).</summary>
    private static int MinValue(string key) =>
      key.StartsWith("vret:", StringComparison.Ordinal) || key.StartsWith("iret:", StringComparison.Ordinal) ? 0 :
      key.StartsWith("387@", StringComparison.Ordinal) ? -1 :
      key.StartsWith("371:", StringComparison.Ordinal) ? -1 : int.MinValue;

    // ── shared lookups for the writer ───────────────────────────────────

    internal List<InstructionVI> List => _list;
    internal bool IndexOf(int offset, out int index) => _indexOf.TryGetValue(offset, out index);
    internal FunctionVI? FuncAt(int offset) => _funcAt.TryGetValue(offset, out var f) ? f : null;
    internal List<(int value, int target)> Cases(int offset) => _switches.TryGetValue(offset, out var c) ? c : new List<(int, int)>();
    internal string NativeName(uint rva) => ScriptDisassemblerVI.NativeName(_codec, rva, _names);
    internal int Solved(string key) => _solved.TryGetValue(key, out int v) ? v : 0;
    internal bool IsSolved(string key) => _solved.ContainsKey(key);

    /// <summary>Stack effect with inferred unknowns filled in (unresolved ones count as 0).</summary>
    internal void ResolvedEffect(InstructionVI ins, out int pop, out int push)
    {
      if (Effect(ins, out pop, out push, out string? key)) return;
      int net = Solved(key!);
      switch (OpcodesVI.Spec[ins.Opcode].Kind)
      {
        case OpKindVI.VCall: case OpKindVI.Interop: push = Math.Max(0, net); break;   // pop = args (known)
        case OpKindVI.ArrayLoadN: push = Math.Max(0, net + pop); break;        // pop = 2 (known)
        default: Split(OpcodesVI.Spec[ins.Opcode].Kind, net, out pop, out push); break;
      }
    }

    /// <summary>Pop/push from a net effect: typed store = pointer + value, interop = args -> 1 result.</summary>
    private static void Split(OpKindVI kind, int net, out int pop, out int push)
    {
      switch (kind)
      {
        case OpKindVI.StoreTyped: pop = Math.Max(0, -net); push = 0; break;
        case OpKindVI.Interop: push = 1; pop = Math.Max(0, 1 - net); break;
        case OpKindVI.Unbox: pop = 1; push = Math.Max(0, net + 1); break;
        default: pop = net < 0 ? -net : 0; push = net > 0 ? net : 0; break;
      }
    }

    /// <summary>How many slots an instruction consumes as one value right away (for inferring the producer), or -1.</summary>
    private static int Consumes(InstructionVI next)
    {
      var s = OpcodesVI.Spec[next.Opcode];
      int w = s.Size == 16 ? 2 : 1;
      switch (s.Kind)
      {
        case OpKindVI.StoreLocal: case OpKindVI.StoreArg: case OpKindVI.StoreLocalKeep: return w;
        case OpKindVI.StoreLocals: case OpKindVI.StoreArgs: return s.Wide == 2 ? Op.U16(next, 2) : Op.U8(next, 1);
        case OpKindVI.GlobalStoreN: return Op.Slots(Op.U16(next, 5));
        case OpKindVI.Return: return next.Opcode == 146 ? Op.U8(next, 0) : (int)s.Index;
        case OpKindVI.JumpIf: case OpKindVI.Drop: case OpKindVI.Switch: return 1;
        case OpKindVI.DropN: return Op.U8(next, 0);
        // the value operand on top of the stack
        case OpKindVI.StoreField: case OpKindVI.ArrayStore: return w;
        case OpKindVI.StorePtr: case OpKindVI.JumpCmp: case OpKindVI.Compare: case OpKindVI.Unary: return 1;
        case OpKindVI.Binary: return s.Type == 'v' ? 2 : 1;
        case OpKindVI.StoreFieldN: return Op.Slots(s.Wide == 2 ? Op.U16(next, 2) : Op.U8(next, 1));
        case OpKindVI.LoadField: case OpKindVI.LoadFieldN: case OpKindVI.FieldAddr: case OpKindVI.Deref: case OpKindVI.DerefN:
        case OpKindVI.ArrayCount: case OpKindVI.IncField:
          return 1;   // a pointer
        default: return -1;
      }
    }
  }

  // ── expressions ──────────────────────────────────────────────────────────

  internal sealed class Expr
  {
    public const int Prim = 100, Postfix = 95, Unary = 90, Mul = 80, Add = 70, Shift = 65, Rel = 60, Eq = 55,
                     BAnd = 50, BXor = 45, BOr = 40, Cond = 20;
    public string T;
    public int P;
    public int W = 1;
    public bool Side;
    /// <summary>Comparison parts for negation (op, left, right) or null.</summary>
    public string? CmpOp, CmpL, CmpR;

    public Expr(string t, int p = Prim, int w = 1, bool side = false) { T = t; P = p; W = Math.Max(1, w); Side = side; }
    public static string Wrap(Expr e, int p) => e.P < p ? "(" + e.T + ")" : e.T;
  }

  internal readonly struct Slot
  {
    public readonly Expr E;
    public readonly int Part;
    public Slot(Expr e, int part) { E = e; Part = part; }
    public string Text => E.W == 1 ? E.T : Expr.Wrap(E, Expr.Postfix) + "[" + Part.ToString(CultureInfo.InvariantCulture) + "]";
  }

  // ── statement nodes ─────────────────────────────────────────────────────

  internal abstract class Node { }
  internal sealed class LabelN : Node { public int Off; public LabelN(int o) { Off = o; } }
  internal sealed class StmtN : Node { public string T; public StmtN(string t) { T = t; } }
  internal sealed class GotoN : Node { public int Target; public GotoN(int t) { Target = t; } }
  internal sealed class CondN : Node
  {
    public string Jump, Fall; public int Target;
    public CondN(string jump, string fall, int target) { Jump = jump; Fall = fall; Target = target; }
  }
  internal sealed class RetN : Node { public string T; public RetN(string t) { T = t; } }
  internal sealed class SwitchN : Node
  {
    public string T; public List<(int value, int target)> Cases; public int Default;
    public SwitchN(string t, List<(int, int)> cases, int def) { T = t; Cases = cases; Default = def; }
  }
  internal sealed class IfN : Node { public string Cond; public List<Node> Then; public List<Node>? Else; public IfN(string c, List<Node> t, List<Node>? e) { Cond = c; Then = t; Else = e; } }
  internal sealed class LoopN : Node { public string? Cond; public bool DoWhile; public List<Node> Body; public LoopN(string? c, bool doWhile, List<Node> b) { Cond = c; DoWhile = doWhile; Body = b; } }
  internal sealed class JumpOutN : Node { public bool Break; public JumpOutN(bool brk) { Break = brk; } }
  internal sealed class SwitchBlockN : Node
  {
    public string T;
    public List<(List<string> labels, List<Node> body)> Cases = new List<(List<string>, List<Node>)>();
    public SwitchBlockN(string t) { T = t; }
  }

  /// <summary>Translates and prints one function.</summary>
  internal sealed class FunctionWriter
  {
    private readonly Decompiler _d;
    private readonly FunctionVI _f;
    private readonly List<Node> _out = new List<Node>();
    private List<Slot> _stack = new List<Slot>();
    private int _temps;
    private readonly Dictionary<int, int> _refs = new Dictionary<int, int>();

    public FunctionWriter(Decompiler d, FunctionVI f) { _d = d; _f = f; }

    public void Write(StringBuilder sb)
    {
      Translate();
      int budget = 200_000;
      Structure(_out, ref budget);
      Simplify(_out);
      string ret = _f.Returns == 0 ? "void" : _f.Returns == 1 ? "var" : "var" + _f.Returns;
      var names = ArgNames(out var types);
      // (a name that is not confirmed is marked by the viewer, Settings → Names, not in the text)
      sb.Append("// ").Append(_f.Name).Append(" @ ").Append(_f.Offset.ToString("X6", CultureInfo.InvariantCulture));
      sb.Append('\n');
      sb.Append(ret).Append(' ').Append(_f.Name).Append('(');
      for (int i = 0; i < _f.Args; i++)
      {
        sb.Append(i == 0 ? "" : ", ");
        if (types[i] != null) sb.Append(types[i]).Append(' ');
        sb.Append(names[i] ?? "arg" + i);
      }
      sb.Append(")\n{\n");
      var body = new StringBuilder();
      Print(body, _out, 1);
      string text = body.ToString();
      if (names.Any(n => n != null))
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\barg(\d+)\b", m =>
        {
          int i = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
          return i < names.Length && names[i] != null ? names[i]! : m.Value;
        });
      sb.Append(InlineTemps(text));
      sb.Append("}\n\n");
    }

    private static readonly System.Text.RegularExpressions.Regex TempDef =
      new System.Text.RegularExpressions.Regex(@"^(\s*)(local\d+|s\d+) = (.+);$");
    private static readonly System.Text.RegularExpressions.Regex ConstText =
      new System.Text.RegularExpressions.Regex(@"^(-?\d+(\.\d+)?f?|-?0x[0-9A-F]+|\(1 << \d+\)|joaat\(""[^""]*""\)|key\(""?[\w]+""?, [^()]*\)|&[\w.\[\]>-]+)$");

    /// <summary>
    /// Copy propagation on the printed body: a local written once and read once is replaced by its value.
    /// Constants (numbers, joaat/key literals, addresses) move to their use anywhere later in the same block;
    /// other pure expressions (no calls, no assignments) only into the next statement.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex MemsetZero =
      new System.Text.RegularExpressions.Regex(@"^(\s*)memset\(&([\w.\[\]>-]+), 0, (?:0x[0-9A-F]+|\d+)\);$");
    private static readonly System.Text.RegularExpressions.Regex NewObj =
      new System.Text.RegularExpressions.Regex(@"^(\s*)(obj\d+) = new ([\w.`]+);$");

    /// <summary>obj = new T; f(obj, a, b);  ->  obj = new T(a, b);  // ctor: f   (the constructor call right after newobj)</summary>
    private static void MergeConstructors(List<string> lines)
    {
      for (int i = 0; i + 1 < lines.Count; i++)
      {
        var n = NewObj.Match(lines[i]);
        if (!n.Success) continue;
        string obj = n.Groups[2].Value;
        var c = System.Text.RegularExpressions.Regex.Match(lines[i + 1], @"^(\s*)([\w.]*?(?:func_\w+|[\w]+::[\w]+))\(" + obj + @"(?:, (.*))?\);$");
        if (!c.Success || c.Groups[1].Value != n.Groups[1].Value) continue;
        string args = c.Groups[3].Success ? c.Groups[3].Value : "";
        // the arguments must not mention the object itself (it is not constructed yet)
        if (System.Text.RegularExpressions.Regex.IsMatch(args, @"\b" + obj + @"\b")) continue;
        lines[i] = n.Groups[1].Value + obj + " = new " + n.Groups[3].Value + "(" + args + ");  // ctor: " + c.Groups[2].Value;
        lines.RemoveAt(i + 1);
      }
    }

    private static string InlineTemps(string body)
    {
      var lines = body.Split('\n').ToList();
      MergeConstructors(lines);
      // temporaries used once go into their use (again after the jump passes: their merged values make new ones)
      void InlineOnce()
      {
      for (int pass = 0; pass < 4; pass++)
      {
        bool changed = false;
        string all = string.Join("\n", lines);
        var counts = new Dictionary<string, int>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(all, @"&?\b(?:local\d+|s\d+)\b"))
        {
          string v = m.Value.TrimStart('&');
          counts[v] = counts.TryGetValue(v, out int c) ? c + 1 : 1;
          if (m.Value.StartsWith("&", StringComparison.Ordinal)) counts[v] = 1000;   // address taken: keep
        }
        for (int i = 0; i < lines.Count; i++)
        {
          var d = TempDef.Match(lines[i]);
          if (!d.Success) continue;
          string v = d.Groups[2].Value, e = d.Groups[3].Value;
          // pointer to a stable place, used only as v->f inside the defining block: v->f  ->  X.f
          if (System.Text.RegularExpressions.Regex.IsMatch(e, @"^&[\w]+(\[\d+\])?(\.\w+)*$") && counts.TryGetValue(v, out int pn) && pn < 1000)
          {
            int defs = System.Text.RegularExpressions.Regex.Matches(all, @"\b" + v + @" = ").Count;
            int arrows = System.Text.RegularExpressions.Regex.Matches(all, @"\b" + v + @"->").Count;
            string ind = d.Groups[1].Value;
            int end = i + 1;
            while (end < lines.Count && (lines[end].Length == 0 || lines[end].StartsWith(ind, StringComparison.Ordinal) && !(lines[end].Trim() == "}" && lines[end].Length - lines[end].TrimStart().Length < ind.Length)))
              end++;
            int inRange = 0;
            for (int k = i + 1; k < end; k++) inRange += System.Text.RegularExpressions.Regex.Matches(lines[k], @"\b" + v + @"->").Count;
            if (defs == 1 && arrows == pn - 1 && inRange == arrows && arrows > 0)
            {
              string target = e.Substring(1).Replace("$", "$$");
              for (int k = i + 1; k < end; k++) lines[k] = System.Text.RegularExpressions.Regex.Replace(lines[k], @"\b" + v + @"->", target + ".");
              lines.RemoveAt(i); i--; changed = true; continue;
            }
          }
          // literal constant written once, read several times inside its block: substitute everywhere
          if (ConstText.IsMatch(e) && !e.StartsWith("&", StringComparison.Ordinal) && counts.TryGetValue(v, out int cn) && cn > 2 && cn < 1000 &&
              System.Text.RegularExpressions.Regex.Matches(all, @"\b" + v + @" (=|\+=|-=|\*=|/=|\|=|&=)").Count == 1 &&
              !System.Text.RegularExpressions.Regex.IsMatch(all, @"\b" + v + @"(\+\+|--)"))
          {
            string ind = d.Groups[1].Value;
            int end = i + 1;
            while (end < lines.Count && (lines[end].Length == 0 || lines[end].StartsWith(ind, StringComparison.Ordinal))) end++;
            int inRange = 0;
            for (int k = i + 1; k < end; k++) inRange += System.Text.RegularExpressions.Regex.Matches(lines[k], @"\b" + v + @"\b").Count;
            if (inRange == cn - 1)
            {
              for (int k = i + 1; k < end; k++) lines[k] = System.Text.RegularExpressions.Regex.Replace(lines[k], @"\b" + v + @"\b", e.Replace("$", "$$"));
              lines.RemoveAt(i); i--; changed = true; continue;
            }
          }
          if (!counts.TryGetValue(v, out int n) || n != 2 || System.Text.RegularExpressions.Regex.IsMatch(e, @"\b" + v + @"\b")) continue;
          bool isConst = ConstText.IsMatch(e);
          bool pure = isConst || (!e.Contains('(') && !e.Contains('=') && !e.Contains("++") && !e.Contains("--"));
          string indent = d.Groups[1].Value;
          if (!pure)
          {
            // a call result used once in the next statement, where nothing before it is evaluated by a call
            if (e.Contains(" = ") || i + 1 >= lines.Count || !lines[i + 1].StartsWith(indent, StringComparison.Ordinal) ||
                (lines[i + 1].Length > indent.Length && lines[i + 1][indent.Length] == ' ')) continue;
            var um = System.Text.RegularExpressions.Regex.Match(lines[i + 1], @"\b" + v + @"\b");
            if (!um.Success) continue;
            string prefix = lines[i + 1].Substring(0, um.Index);
            if (System.Text.RegularExpressions.Regex.Matches(prefix, @"[\w\])]\(").Count > 1) continue;
            if (prefix.Contains("&&") || prefix.Contains("||") || prefix.Contains(" ? ") || RepeatedAt(lines[i + 1], um.Index)) continue;
            bool whole = System.Text.RegularExpressions.Regex.IsMatch(lines[i + 1], @"^\s*(return |[\w.\[\]>-]+ = )" + v + @";$");
            string r2 = whole || IsPrimaryText(e) ? e : "(" + e + ")";
            lines[i + 1] = lines[i + 1].Substring(0, um.Index) + r2 + lines[i + 1].Substring(um.Index + v.Length);
            lines.RemoveAt(i); i--; changed = true;
            continue;
          }
          int use = -1;
          for (int k = i + 1; k < lines.Count; k++)
          {
            string l = lines[k];
            if (l.TrimStart().StartsWith("L_", StringComparison.Ordinal) || l.Trim() == "{" || l.Trim() == "}" || !l.StartsWith(indent, StringComparison.Ordinal) ||
                (l.Length > indent.Length && l[indent.Length] == ' ')) break;            // block boundary or deeper nesting
            if (System.Text.RegularExpressions.Regex.IsMatch(l, @"\b" + v + @"\b")) { use = k; break; }
            if (!isConst) break;                                                      // non-constants: next statement only
          }
          if (use < 0) continue;
          // a value read once must not move into a loop's test, which runs again on every pass
          if (!isConst)
          {
            var um2 = System.Text.RegularExpressions.Regex.Match(lines[use], @"\b" + v + @"\b");
            if (RepeatedAt(lines[use], um2.Index)) continue;
          }
          bool wholeUse = System.Text.RegularExpressions.Regex.IsMatch(lines[use], @"^\s*(return |[\w.\[\]>-]+ = )" + v + @";$");
          string repl = isConst || wholeUse || IsPrimaryText(e) ? e : "(" + e + ")";
          string ul = lines[use];
          // (&x)->f  ->  x.f
          if (repl.StartsWith("&", StringComparison.Ordinal))
            ul = System.Text.RegularExpressions.Regex.Replace(ul, @"\b" + v + @"->", repl.Substring(1).Replace("$", "$$") + ".");
          ul = System.Text.RegularExpressions.Regex.Replace(ul, @"\b" + v + @"\b", (repl.StartsWith("&", StringComparison.Ordinal) ? "(" + repl + ")" : repl).Replace("$", "$$"));
          lines[use] = ul;
          lines.RemoveAt(i); i--;
          changed = true;
        }
        if (!changed) break;
      }
      }
      InlineOnce();
      FoldStructLiterals(lines);
      ForLoops(lines);
      // constant tests first, before their branches become ?: (the dead branch goes either way)
      if (!NoReadability) ForEachFunction(lines, f => { for (int round = 0; round < 8 && ConstantIfs(f); round++) { } });
      if (!NoGotoPasses)
      {
        // each pass can open the way for another (a copied return makes a switch tree whole)
        // (until nothing changes; the cap only guards against a pass undoing another)
        for (int outer = 0; outer < 12; outer++)
        {
          // a label nothing jumps to any more stands between a switch and its join (pattern B) or a block and its
          // follower: drop those first
          bool any = DropDeadJumps(lines);
          if (RemoveUnusedLabels(lines)) any = true;
          // most functions have no jumps left: only the nested-if merge applies to them
          bool hasGoto = false;
          foreach (var l in lines) if (l.Contains("goto L_")) { hasGoto = true; break; }
          if (hasGoto)
          {
            if (!NoChoicePasses && ValueSinks(lines)) any = true;
            for (int round = 0; round < 8 && HashSwitches(lines); round++) any = true;
            for (int round = 0; round < 8 && SwitchJoins(lines); round++) any = true;
            if (TailDuplicate(lines)) any = true;
          }
          for (int round = 0; round < 8 && IfGotos(lines); round++) any = true;
          if (hasGoto && BottomTestedLoops(lines)) any = true;
          if (hasGoto && LoopJumps(lines)) any = true;
          if (hasGoto)
            for (int round = 0; round < 8 && SkipToBlockEnd(lines); round++) any = true;
          if (hasGoto)
            for (int round = 0; round < 8 && MoveSingleTargets(lines); round++) any = true;
          if (hasGoto && !NoChoicePasses)
          {
            // a merged value in one line makes the tail after a chain short enough to copy
            for (int round = 0; round < 8 && AssignChoices(lines); round++) any = true;
            if (SinkTail(lines)) any = true;
            if (LoopValueBreak(lines)) any = true;
          }
          if (!any) break;
        }
        // labels nothing jumps to any more
        RemoveUnusedLabels(lines);
        // the jumps left to a label further down the same block: breaks out of a block around them
        if (!NoBlockBreaks && BlockBreaks(lines)) RemoveUnusedLabels(lines);
        // values merged into one temporary by if/else: x = c ? a : b
        if (!NoChoicePasses)
        {
          bool chose = false;
          for (int round = 0; round < 8 && AssignChoices(lines); round++) chose = true;
          if (chose) InlineOnce();
          // if (!(a != 1 && a != 2))  ->  if (a == 1 || a == 2)
          for (int i = 0; i < lines.Count; i++)
          {
            if (!lines[i].Contains("if (!(")) continue;
            string t = lines[i].TrimStart();
            string pre = lines[i].Substring(0, lines[i].Length - t.Length);
            if (t.StartsWith("else ", StringComparison.Ordinal)) { pre += "else "; t = t.Substring(5); }
            var sp = SplitIf(t);
            if (sp == null || !sp.Value.cond.StartsWith("!(", StringComparison.Ordinal)) continue;
            string nc = DeMorgan(sp.Value.cond);
            if (nc != sp.Value.cond) lines[i] = pre + "if (" + nc + ")" + (sp.Value.rest.Length > 0 ? " " + sp.Value.rest : "");
          }
        }
      }
      for (int i = 0; i < lines.Count; i++)
      {
        // tmpN = {}; memset(&tmpN, 0, n); X = tmpN;  ->  X = {};
        var z = System.Text.RegularExpressions.Regex.Match(lines[i], @"^(\s*)(tmp\d+) = \{\};(  // \d+ slots?)?$");
        if (z.Success && i + 2 < lines.Count && lines[i + 1].Trim() == "memset(&" + z.Groups[2].Value + ", 0, " + lines[i + 1].Trim().Split(", ").Last() &&
            System.Text.RegularExpressions.Regex.IsMatch(lines[i + 2], @"^\s*[^=]+ = " + z.Groups[2].Value + @";") &&
            !string.Join("\n", lines.Skip(i + 3)).Contains(z.Groups[2].Value))
        {
          lines[i + 2] = System.Text.RegularExpressions.Regex.Replace(lines[i + 2], @"\b" + z.Groups[2].Value + @";", "{};");
          lines.RemoveRange(i, 2);
        }
        // Convert.ToInt32(box<E>(x))  ->  (int)x   (enum to int)
        if (lines[i].Contains("Convert.ToInt32(box<"))
          lines[i] = System.Text.RegularExpressions.Regex.Replace(lines[i], @"Convert\.ToInt32\(box<\w+>\(([^()]*(?:\([^()]*\))*[^()]*)\)\)", "(int)$1");
      }
      // memset(&x, 0, n);  ->  x = {};   (initobj: the value set to its default)
      for (int i = 0; i < lines.Count; i++)
      {
        if (!lines[i].Contains("memset(&")) continue;
        lines[i] = MemsetZero.Replace(lines[i], "$1$2 = {};");
      }
      // constant tests, empty then-blocks, copies nobody reads
      if (!NoReadability)
        ForEachFunction(lines, f =>
        {
          for (int round = 0; round < 8 && ConstantIfs(f); round++) { }
          for (int round = 0; round < 8 && EmptyThen(f); round++) { }
          DropAfterJumps(f);
          DeadCopies(f);
        });
      // locals named after the native that sets them (ped77, coords80)
      if (!NoLocalNames) NameLocals(lines);
      return string.Join("\n", lines);
    }

    /// <summary>
    /// Whether position <paramref name="at"/> of a line lies in a part that runs on every pass of a loop: the test of
    /// "while (...)", the test or step of "for (init; test; step)" (its init runs once).
    /// </summary>
    private static bool RepeatedAt(string line, int at)
    {
      string t = line.TrimStart();
      int off = line.Length - t.Length;
      if (t.StartsWith("while (", StringComparison.Ordinal)) return true;
      if (!t.StartsWith("for (", StringComparison.Ordinal)) return false;
      int semi = t.IndexOf(';');
      return semi < 0 || at - off > semi;
    }

    private static readonly System.Text.RegularExpressions.Regex SwLe =
      new System.Text.RegularExpressions.Regex(@"^if \((\w+) <= (.+)\)$");
    private static readonly System.Text.RegularExpressions.Regex SwEq =
      new System.Text.RegularExpressions.Regex(@"^if \((\w+) == (.+)\) goto (L_[0-9A-F]+);$");
    private static readonly System.Text.RegularExpressions.Regex SwNe =
      new System.Text.RegularExpressions.Regex(@"^if \((\w+) != (.+?)\)(?: (.+;))?$");
    private const string AfterTree = "L_NEXT";
    private static readonly System.Text.RegularExpressions.Regex SwEqB =
      new System.Text.RegularExpressions.Regex(@"^if \((\w+) == (.+)\)$");
    private static readonly System.Text.RegularExpressions.Regex SwEqT =
      new System.Text.RegularExpressions.Regex(@"^if \((\w+) == (.+?)\) (\S.*;)$");
    private static readonly System.Text.RegularExpressions.Regex LabelLine =
      new System.Text.RegularExpressions.Regex(@"^\s*(L_[0-9A-F]+):$");

    /// <summary>Whether the line continues an if: "else" or "else if (...)".</summary>
    private static bool IsElse(string line)
    {
      string t = line.Trim();
      return t == "else" || t.StartsWith("else if (", StringComparison.Ordinal);
    }

    private static bool IsTerminator(string t) =>
      t.StartsWith("return", StringComparison.Ordinal) && t.EndsWith(";", StringComparison.Ordinal) ||
      t.StartsWith("goto L_", StringComparison.Ordinal) || t == "break;" || t == "continue;";

    /// <summary>
    /// A switch on a hash compiles to a binary search: if (v &lt;= K) { if (v == A) goto La; ... default } ... default.
    /// This rebuilds switch (v) { case A: ... } and moves each case's block (a label only this switch jumps to,
    /// entered by no fall-through and left by return/goto) into its case. Returns true if anything changed.
    /// </summary>
    private static bool HashSwitches(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      bool changed = false;
      for (int i = 0; i < lines.Count; i++)
      {
        string t0 = lines[i].TrimStart();
        var le0 = SwLe.Match(t0); var eq0 = SwEq.Match(t0);
        if (!le0.Success && !eq0.Success) continue;
        string v = le0.Success ? le0.Groups[1].Value : eq0.Groups[1].Value;
        int ind = Ind(lines[i]);
        var cases = new List<(string k, string label)>();
        string? def = null;
        int les = 0;
        // parses a sequence at `at` with indentation `id`; returns the index after its default line, or -1
        int Seq(int at, int id)
        {
          while (at < lines.Count)
          {
            string l = lines[at];
            if (l.Trim().Length == 0) { at++; continue; }
            if (Ind(l) != id) return -1;
            string t = l.Trim();
            var le = SwLe.Match(t);
            if (le.Success && le.Groups[1].Value == v)
            {
              if (at + 1 >= lines.Count || lines[at + 1].Trim() != "{" || Ind(lines[at + 1]) != id) return -1;
              int after = Seq(at + 2, id + 4);
              if (after < 0 || after >= lines.Count || lines[after].Trim() != "}" || Ind(lines[after]) != id) return -1;
              les++;
              at = after + 1;
              continue;
            }
            var eq = SwEq.Match(t);
            if (eq.Success && eq.Groups[1].Value == v) { cases.Add((eq.Groups[2].Value, eq.Groups[3].Value)); at++; continue; }
            // a leaf whose target was copied in: if (v == K) return x;
            var eqt = SwEqT.Match(t);
            if (eqt.Success && eqt.Groups[1].Value == v && IsTerminator(eqt.Groups[3].Value))
            { cases.Add((eqt.Groups[2].Value, "=" + eqt.Groups[3].Value)); at++; continue; }
            // if (v == K) { ...; return; }  : a leaf with its body in place
            var eqb = SwEqB.Match(t);
            if (eqb.Success && eqb.Groups[1].Value == v && at + 1 < lines.Count && lines[at + 1].Trim() == "{" && Ind(lines[at + 1]) == id)
            {
              int bc = at + 2;
              while (bc < lines.Count && !(lines[bc].Trim().Length > 0 && Ind(lines[bc]) <= id)) bc++;
              if (bc >= lines.Count || lines[bc].Trim() != "}" || Ind(lines[bc]) != id) return -1;
              int lastB = bc - 1; while (lastB > at + 1 && lines[lastB].Trim().Length == 0) lastB--;
              if (lastB <= at + 1 || !IsTerminator(lines[lastB].Trim()) || Ind(lines[lastB]) != id + 4) return -1;
              var rel = new List<string>();
              for (int q = at + 2; q <= lastB; q++) rel.Add(lines[q].Trim().Length == 0 ? "" : new string(' ', Ind(lines[q]) - id - 4) + lines[q].TrimStart());
              if (rel.Any(x => x.Trim() == "break;" || LabelLine.IsMatch(x))) return -1;
              cases.Add((eqb.Groups[2].Value, "=" + string.Join("\u0001", rel)));
              at = bc + 1;
              continue;
            }
            // if (v != A && v != B) default;  : A and B go on after the tree
            var spl = SplitIf(lines[at]);
            if (spl != null && spl.Value.rest.Length > 0 && spl.Value.cond.Contains(" && "))
            {
              var parts = SplitTopAnd(spl.Value.cond);
              var keys = new List<string>();
              foreach (var p in parts)
              {
                var pm = System.Text.RegularExpressions.Regex.Match(p, @"^(\w+) != (.+)$");
                if (!pm.Success || pm.Groups[1].Value != v) { keys = null; break; }
                keys.Add(pm.Groups[2].Value);
              }
              if (keys != null)
              {
                string rest2 = spl.Value.rest;
                if (!IsTerminator(rest2)) return -1;
                if (def == null) def = rest2; else if (def != rest2) return -1;
                foreach (var key in keys) cases.Add((key, AfterTree));
                return at + 1;
              }
            }
            // if (v != A) { if (v != B) default; }  : A and B go on after the tree (to the label that follows it)
            var ne = SwNe.Match(t);
            if (ne.Success && ne.Groups[1].Value == v)
            {
              int after = Neg(at, id);
              if (after < 0) return -1;
              return after;
            }
            if (!IsTerminator(t)) return -1;
            if (def == null) def = t; else if (def != t) return -1;
            return at + 1;
          }
          return -1;
        }
        int Neg(int at, int id)
        {
          string t = lines[at].Trim();
          var ne = SwNe.Match(t);
          if (!ne.Success || ne.Groups[1].Value != v) return -1;
          string rest = ne.Groups[3].Value;
          // if (v != K) { return; }  is the same as  if (v != K) return;
          if (rest.Length == 0 && at + 3 < lines.Count && lines[at + 1].Trim() == "{" && lines[at + 3].Trim() == "}" &&
              Ind(lines[at + 1]) == id && Ind(lines[at + 3]) == id && Ind(lines[at + 2]) == id + 4 && IsTerminator(lines[at + 2].Trim()))
          {
            string term = lines[at + 2].Trim();
            if (def == null) def = term; else if (def != term) return -1;
            cases.Add((ne.Groups[2].Value, AfterTree));
            return at + 4;
          }
          if (rest.Length > 0)
          {
            if (!IsTerminator(rest)) return -1;
            if (def == null) def = rest; else if (def != rest) return -1;
            cases.Add((ne.Groups[2].Value, AfterTree));
            return at + 1;
          }
          if (at + 1 >= lines.Count || lines[at + 1].Trim() != "{" || Ind(lines[at + 1]) != id) return -1;
          int inner = Neg(at + 2, id + 4);
          if (inner < 0 || inner >= lines.Count || lines[inner].Trim() != "}" || Ind(lines[inner]) != id) return -1;
          cases.Add((ne.Groups[2].Value, AfterTree));
          return inner + 1;
        }
        int end = Seq(i, ind);
        // cases that go on after the tree jump to the label right after it
        bool hasAfter = end > 0 && cases.Any(c => c.label == AfterTree);
        if (hasAfter)
        {
          int nl = end; while (nl < lines.Count && lines[nl].Trim().Length == 0) nl++;
          var lm = nl < lines.Count ? LabelLine.Match(lines[nl]) : System.Text.RegularExpressions.Match.Empty;
          // no label: the code right after the tree follows the switch, so those cases break out of it
          string afterTarget = lm.Success ? lm.Groups[1].Value : "=break;";
          for (int c = 0; c < cases.Count; c++) if (cases[c].label == AfterTree) cases[c] = (cases[c].k, afterTarget);
        }
        if (end < 0 || def == null || cases.Count < 3 || (les == 0 && cases.Count < 4)) continue;
        if (cases.Select(c => c.k).Distinct().Count() != cases.Count) continue;
        // the tree must end its block (next line: a label, a closing brace, the next case or the end)
        int nx = end; while (nx < lines.Count && lines[nx].Trim().Length == 0) nx++;
        // (code right after the tree is fine when some cases fall through to it)
        if (nx < lines.Count && !LabelLine.IsMatch(lines[nx]) && Ind(lines[nx]) >= ind && !hasAfter) continue;

        // references to each label outside this tree
        var refs = new Dictionary<string, int>();
        for (int k = 0; k < lines.Count; k++)
        {
          if (k >= i && k < end) continue;
          foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(lines[k], @"goto (L_[0-9A-F]+);"))
            refs[m.Groups[1].Value] = refs.TryGetValue(m.Groups[1].Value, out int c) ? c + 1 : 1;
        }
        // a label's block: from its line to the next label of the same indentation or the end of its block
        (int from, int to, int bodyInd)? Block(string label)
        {
          int at = -1;
          for (int k = end; k < lines.Count; k++) { var m = LabelLine.Match(lines[k]); if (m.Success && m.Groups[1].Value == label) { at = k; break; } }
          if (at < 0) return null;
          int li = Ind(lines[at]);
          int prev = at - 1; while (prev >= 0 && lines[prev].Trim().Length == 0) prev--;
          if (prev < 0 || !IsTerminator(lines[prev].Trim()) || Ind(lines[prev]) != li + 2) return null;   // fall-through into it
          int e = at + 1;
          while (e < lines.Count && !(LabelLine.IsMatch(lines[e]) && Ind(lines[e]) <= li) && !(lines[e].Trim() == "}" && Ind(lines[e]) <= li)) e++;
          int last = e - 1; while (last > at && lines[last].Trim().Length == 0) last--;
          if (last <= at || !IsTerminator(lines[last].Trim()) || Ind(lines[last]) != li + 2) return null;
          // a break in the block (of a loop around the switch) would bind to the switch once moved
          for (int k = at + 1; k < e; k++) if (lines[k].Trim() == "break;") return null;
          return (at, last + 1, li + 2);   // trailing blank lines stay where they are
        }
        string Key(string k)
        {
          // a hash printed as a float by the u32 heuristic
          if (System.Text.RegularExpressions.Regex.IsMatch(k, @"^-?\d+\.\d+f$") &&
              float.TryParse(k.TrimEnd('f'), NumberStyles.Float, CultureInfo.InvariantCulture, out float fv))
            return "0x" + ((uint)BitConverter.SingleToInt32Bits(fv)).ToString("X8", CultureInfo.InvariantCulture);
          return k;
        }
        var remove = new List<(int from, int to)>();
        string pad1 = new string(' ', ind + 4), pad2 = new string(' ', ind + 8);
        void Body(string target, List<string> into)
        {
          if (target.StartsWith("=", StringComparison.Ordinal))
          {
            foreach (var part in target.Substring(1).Split('\u0001')) into.Add(part.Length == 0 ? "" : pad2 + part);
            return;
          }
          var b = refs.ContainsKey(target) ? null : Block(target);
          if (b == null) { into.Add(pad2 + "goto " + target + ";"); return; }
          var (from, to, bi) = b.Value;
          for (int k = from + 1; k < to; k++)
            into.Add(lines[k].Trim().Length == 0 ? "" : new string(' ', Math.Max(0, Ind(lines[k]) - bi + ind + 8)) + lines[k].TrimStart());
          remove.Add((from, to));
          refs[target] = 1000;   // moved: never twice
        }
        // arms in code order; arms with the same body share it (case a: case b: ...); a default that jumps where
        // some cases jump joins their arm
        string? defTarget = def.StartsWith("goto L_", StringComparison.Ordinal) ? def.Substring(5, def.Length - 6) : null;
        bool defJoined = false;
        var armsOut = new List<(List<string> labels, List<string> body)>();
        foreach (var g in cases.GroupBy(c => c.label).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
          var body = new List<string>();
          Body(g.Key, body);
          var labels = g.Select(c => pad1 + "case " + Key(c.k) + ":").ToList();
          if (defTarget != null && g.Key == defTarget) { labels.Add(pad1 + "default:"); defJoined = true; }
          int same = armsOut.FindIndex(a => a.body.SequenceEqual(body));
          if (same >= 0) armsOut[same].labels.AddRange(labels); else armsOut.Add((labels, body));
        }
        var outLines = new List<string> { new string(' ', ind) + "switch (" + v + ")", new string(' ', ind) + "{" };
        foreach (var (labels, body) in armsOut) { outLines.AddRange(labels); outLines.AddRange(body); }
        if (!defJoined)
        {
          var defBody = new List<string>();
          if (defTarget != null) Body(defTarget, defBody);
          else defBody.Add(pad2 + def);
          outLines.Add(pad1 + "default:");
          outLines.AddRange(defBody);
        }
        outLines.Add(new string(' ', ind) + "}");
        // apply: remove moved blocks (they are after the tree), then replace the tree
        foreach (var (from, to) in remove.OrderByDescending(r => r.from)) lines.RemoveRange(from, to - from);
        lines.RemoveRange(i, end - i);
        lines.InsertRange(i, outLines);
        i += outLines.Count - 1;
        changed = true;
      }
      return changed;
    }

    /// <summary>Test switch: SPARKIV_NO_GOTO_PASSES=1 turns the switch / tail passes off (to compare output and speed).</summary>
    // for comparisons (also set by tools/DecompilerCheck through ScriptDecompilerVI): without the control-flow text
    // passes, without the merged-value passes (ValueSinks, SinkTail, LoopValueBreak, AssignChoices)
    internal static bool NoGotoPasses = Environment.GetEnvironmentVariable("SPARKIV_NO_GOTO_PASSES") == "1";
    internal static bool NoChoicePasses = Environment.GetEnvironmentVariable("SPARKIV_NO_VALUE_PASSES") == "1";
    internal static bool NoBlockBreaks = Environment.GetEnvironmentVariable("SPARKIV_NO_BLOCK_BREAKS") == "1";
    internal static bool NoLocalNames = Environment.GetEnvironmentVariable("SPARKIV_NO_LOCAL_NAMES") == "1";
    internal static bool NoReadability = Environment.GetEnvironmentVariable("SPARKIV_NO_READABILITY") == "1";

    /// <summary>The text passes on one function's text (tests).</summary>
    internal static string RunTextPasses(string text) => InlineTemps(text.Replace("\r\n", "\n"));

    private static readonly System.Text.RegularExpressions.Regex GotoLine =
      new System.Text.RegularExpressions.Regex(@"^(\s*)(if \((.*)\) )?goto (L_[0-9A-F]+);$");

    /// <summary>
    /// goto L / if (c) goto L, where L's block is at most three plain statements ending in a return: the block is
    /// copied to the jump (if (c) return x;). A label nothing jumps to any more is removed, and its block too when
    /// nothing falls into it.
    /// </summary>
    /// <summary>
    /// The label control reaches by falling through from line <paramref name="from"/>: blank lines and the closing
    /// braces of plain if / else blocks are skipped (a loop, do or switch brace is not a fall-through). Null if the
    /// next statement is not a label.
    /// </summary>
    private static string? FallsTo(List<string> lines, int from)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      int q = from;
      while (q < lines.Count)
      {
        string t = lines[q].Trim();
        if (t.Length == 0) { q++; continue; }
        if (t == "}")
        {
          // the head of the block this brace closes
          int bi = Ind(lines[q]), open = q - 1, d = 0;
          for (; open >= 0; open--)
          {
            string ot = lines[open].Trim();
            if (Ind(lines[open]) != bi) continue;
            if (ot == "}" || ot.StartsWith("} while", StringComparison.Ordinal)) d++;
            else if (ot == "{") { if (d == 0) break; d--; }
          }
          if (open <= 0) return null;
          string head = lines[open - 1].Trim();
          bool plain = head == "else" || head.StartsWith("if (", StringComparison.Ordinal) || head.StartsWith("else if (", StringComparison.Ordinal);
          if (!plain) return null;
          // an if whose else follows: falling out of the then-part skips the else
          int nx = q + 1; while (nx < lines.Count && lines[nx].Trim().Length == 0) nx++;
          if (nx < lines.Count && (lines[nx].Trim() == "else" || lines[nx].TrimStart().StartsWith("else if (", StringComparison.Ordinal)))
          {
            // skip the whole else chain: find its end at the same indentation
            int e = nx;
            while (e < lines.Count)
            {
              string et = lines[e].Trim();
              if (et == "else" || et.StartsWith("else if (", StringComparison.Ordinal))
              {
                // the else's block: "{" ... "}" at indentation bi
                int b = e + 1; while (b < lines.Count && lines[b].Trim().Length == 0) b++;
                if (b >= lines.Count || lines[b].Trim() != "{" || Ind(lines[b]) != bi) return null;
                int c = b + 1; while (c < lines.Count && !(lines[c].Trim() == "}" && Ind(lines[c]) == bi)) c++;
                if (c >= lines.Count) return null;
                e = c + 1; while (e < lines.Count && lines[e].Trim().Length == 0) e++;
                if (e < lines.Count && (lines[e].Trim() == "else" || lines[e].TrimStart().StartsWith("else if (", StringComparison.Ordinal))) continue;
                break;
              }
              break;
            }
            q = e;
            continue;
          }
          q++;
          continue;
        }
        var lm = LabelLine.Match(lines[q]);
        return lm.Success ? lm.Groups[1].Value : null;
      }
      return null;
    }

    private static bool TailDuplicate(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      // goto L; right before L: (also across the closing braces of plain if/else blocks)  ->  (nothing)
      bool dropped = false;
      for (int k = 0; k + 1 < lines.Count; k++)
      {
        var bg = System.Text.RegularExpressions.Regex.Match(lines[k], @"^\s*goto (L_[0-9A-F]+);$");
        if (!bg.Success) continue;
        if (FallsTo(lines, k + 1) == bg.Groups[1].Value) { lines.RemoveAt(k); k--; dropped = true; }
      }
      // the blocks: label -> statements (trimmed), only short return blocks
      var blocks = new Dictionary<string, List<string>>();
      for (int k = 0; k < lines.Count; k++)
      {
        var m = LabelLine.Match(lines[k]);
        if (!m.Success) continue;
        int li = Ind(lines[k]);
        var body = new List<string>();
        bool ok = true;
        int e = k + 1;
        for (; e < lines.Count; e++)
        {
          string t = lines[e].Trim();
          if (t.Length == 0) continue;
          if (LabelLine.IsMatch(lines[e]) || Ind(lines[e]) <= li) break;
          if (Ind(lines[e]) != li + 2 || t == "{" || t == "}" || t.EndsWith(")", StringComparison.Ordinal) || t.Contains("goto ") ||
              t.EndsWith("break;", StringComparison.Ordinal) || t.EndsWith("continue;", StringComparison.Ordinal) ||
              t.StartsWith("case ", StringComparison.Ordinal) || t.StartsWith("default:", StringComparison.Ordinal)) { ok = false; break; }
          body.Add(t);
          if (t.StartsWith("return", StringComparison.Ordinal)) { e++; break; }
        }
        if (!ok || body.Count == 0 || body.Count > 3 || !body[^1].StartsWith("return", StringComparison.Ordinal)) continue;
        blocks[m.Groups[1].Value] = body;
      }
      if (blocks.Count == 0 && !dropped) return false;
      bool any = dropped;
      for (int k = 0; k < lines.Count; k++)
      {
        var g = GotoLine.Match(lines[k]);
        if (!g.Success || !blocks.TryGetValue(g.Groups[4].Value, out var body)) continue;
        string ind = g.Groups[1].Value;
        var repl = new List<string>();
        if (!g.Groups[2].Success) repl.AddRange(body.Select(b => ind + b));
        else if (body.Count == 1) repl.Add(ind + "if (" + g.Groups[3].Value + ") " + body[0]);
        else
        {
          repl.Add(ind + "if (" + g.Groups[3].Value + ")");
          repl.Add(ind + "{");
          repl.AddRange(body.Select(b => ind + "    " + b));
          repl.Add(ind + "}");
        }
        lines.RemoveAt(k);
        lines.InsertRange(k, repl);
        k += repl.Count - 1;
        any = true;
      }
      if (!any) return false;
      // labels nothing jumps to any more (a dropped jump can leave one too)
      var refs = new HashSet<string>();
      foreach (var l in lines)
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(l, @"goto (L_[0-9A-F]+);")) refs.Add(m.Groups[1].Value);
      for (int k = lines.Count - 1; k >= 0; k--)
      {
        var m = LabelLine.Match(lines[k]);
        if (!m.Success || refs.Contains(m.Groups[1].Value)) continue;
        int li = Ind(lines[k]);
        int prev = k - 1; while (prev >= 0 && lines[prev].Trim().Length == 0) prev--;
        bool dead = prev >= 0 && IsTerminator(lines[prev].Trim()) && Ind(lines[prev]) == li + 2 && blocks.ContainsKey(m.Groups[1].Value);
        if (dead)
        {
          int e = k + 1;
          while (e < lines.Count && !(LabelLine.IsMatch(lines[e]) && Ind(lines[e]) <= li) && !(lines[e].Trim().Length > 0 && Ind(lines[e]) <= li)) e++;
          // keep trailing blank lines
          int last = e - 1; while (last > k && lines[last].Trim().Length == 0) last--;
          lines.RemoveRange(k, last + 1 - k);
        }
        else lines.RemoveAt(k);
      }
      return true;
    }

    /// <summary>
    /// A labeled block that exactly one jump reaches, that nothing falls into and that ends in a jump itself moves to
    /// that jump: if (c) goto L; ... L: S; return;  ->  if (c) { S; return; } ...
    /// </summary>
    private static bool MoveSingleTargets(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      var refs = new Dictionary<string, int>();
      for (int k = 0; k < lines.Count; k++)
      {
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(lines[k], @"goto (L_[0-9A-F]+);"))
          refs[m.Groups[1].Value] = refs.TryGetValue(m.Groups[1].Value, out int c) ? c + 1 : 1;
      }
      bool movedAny = false;
      var skip = new HashSet<string>();   // labels found not movable (stays true: the block does not change)
      for (int iter = 0; iter < 2000; iter++)
      {
        bool moved = false;
        var labelAt = new Dictionary<string, int>();
        for (int q = 0; q < lines.Count; q++)
        {
          if (lines[q].Length == 0 || lines[q][lines[q].Length - 1] != ':') continue;
          var lm = LabelLine.Match(lines[q]); if (lm.Success) labelAt[lm.Groups[1].Value] = q;
        }
      for (int k = 0; k < lines.Count && !moved; k++)
      {
        if (!lines[k].EndsWith(";", StringComparison.Ordinal) || !lines[k].Contains("goto L_")) continue;
        var g = GotoLine.Match(lines[k]);
        if (!g.Success) continue;
        string label = g.Groups[4].Value;
        if (skip.Contains(label) || !refs.TryGetValue(label, out int r) || r != 1) continue;
        if (!labelAt.TryGetValue(label, out int la)) continue;
        int li = Ind(lines[la]);
        int prev = la - 1; while (prev >= 0 && lines[prev].Trim().Length == 0) prev--;
        if (prev < 0 || !IsTerminator(lines[prev].Trim()) || Ind(lines[prev]) != li + 2) continue;
        int e = la + 1;
        while (e < lines.Count && !(LabelLine.IsMatch(lines[e]) && Ind(lines[e]) <= li) && !(lines[e].Trim().Length > 0 && Ind(lines[e]) <= li)) e++;
        int last = e - 1; while (last > la && lines[last].Trim().Length == 0) last--;
        if (last <= la) continue;
        // a block that does not end in a jump falls into the next label: it moves with an explicit goto to it
        string? fallJ = null;
        if (!IsTerminator(lines[last].Trim()) || Ind(lines[last]) != li + 2)
        {
          if (Ind(lines[last]) < li + 2) continue;
          fallJ = FallsTo(lines, last + 1);
          if (fallJ == null || fallJ == label) continue;
        }
        if (k > la && k <= last) continue;                          // the jump is inside the block
        bool bad = false;
        for (int q = la + 1; q <= last && !bad; q++)
        {
          string t = lines[q].Trim();
          // a break / continue (also "if (c) break;") not bound inside the block would bind to another loop at the
          // jump's place
          bad = LeavesRange(lines, la + 1, q) || LabelLine.IsMatch(lines[q]) ||
                t.StartsWith("case ", StringComparison.Ordinal) || t.StartsWith("default:", StringComparison.Ordinal);
        }
        if (bad) continue;
        // the jump must not sit inside a loop or switch that the block is outside of (break/continue are excluded,
        // so only the code's position changes): fine. Build the replacement.
        string pad = g.Groups[1].Value;
        int baseInd = li + 2;
        var block = new List<string>();
        for (int q = la + 1; q <= last; q++)
          block.Add(lines[q].Trim().Length == 0 ? "" : new string(' ', Math.Max(0, Ind(lines[q]) - baseInd)) + lines[q].TrimStart());
        if (fallJ != null) { block.Add("goto " + fallJ + ";"); refs[fallJ] = refs.TryGetValue(fallJ, out int rj) ? rj + 1 : 1; }
        var repl = new List<string>();
        if (!g.Groups[2].Success) repl.AddRange(block.Select(b => b.Length == 0 ? "" : pad + b));
        else
        {
          repl.Add(pad + "if (" + g.Groups[3].Value + ")");
          repl.Add(pad + "{");
          repl.AddRange(block.Select(b => b.Length == 0 ? "" : pad + "    " + b));
          repl.Add(pad + "}");
        }
        // remove the block first when it lies after the jump, else replace the jump first
        if (la > k)
        {
          lines.RemoveRange(la, last + 1 - la);
          lines.RemoveAt(k);
          lines.InsertRange(k, repl);
        }
        else
        {
          lines.RemoveAt(k);
          lines.InsertRange(k, repl);
          lines.RemoveRange(la, last + 1 - la);
        }
        refs[label] = 0;
        moved = movedAny = true;   // indexes moved: scan again
      }
        if (!moved) break;
      }
      return movedAny;
    }

    /// <summary>The parts of a condition joined by && at the top level (outside brackets and strings).</summary>
    private static List<string> SplitTopAnd(string c)
    {
      var parts = new List<string>(); int depth = 0, start = 0;
      for (int i = 0; i < c.Length; i++)
      {
        char ch = c[i];
        if (ch == '"') { int e = c.IndexOf('"', i + 1); if (e < 0) break; i = e; continue; }
        if (ch == '(' || ch == '[' || ch == '{') depth++;
        else if (ch == ')' || ch == ']' || ch == '}') depth--;
        else if (depth == 0 && string.CompareOrdinal(c, i, " && ", 0, 4) == 0) { parts.Add(c.Substring(start, i - start)); start = i + 4; i += 3; }
      }
      parts.Add(c.Substring(start));
      return parts;
    }

    /// <summary>"if (cond) rest" / "if (cond)" split at the parenthesis that closes the condition, or null.</summary>
    private static (string cond, string rest)? SplitIf(string line)
    {
      string t = line.TrimStart();
      if (!t.StartsWith("if (", StringComparison.Ordinal)) return null;
      int depth = 0;
      for (int i = 3; i < t.Length; i++)
      {
        char ch = t[i];
        if (ch == '"') { int e = t.IndexOf('"', i + 1); if (e < 0) return null; i = e; continue; }
        if (ch == '(') depth++;
        else if (ch == ')' && --depth == 0)
        {
          string rest = t.Substring(i + 1).Trim();
          return (t.Substring(4, i - 4), rest);
        }
      }
      return null;
    }

    /// <summary>!(a != 1 && b < 2)  ->  a == 1 || b >= 2, when every part negates to a plain test; else c unchanged.</summary>
    private static string DeMorgan(string c)
    {
      if (!c.StartsWith("!(", StringComparison.Ordinal)) return c;
      string inner = Negate(c);
      if (inner == c || inner.StartsWith("!", StringComparison.Ordinal)) return c;
      // Negate may keep the brackets ("(a && b)" counts as a primary)
      if (inner.StartsWith("(", StringComparison.Ordinal) && inner.EndsWith(")", StringComparison.Ordinal))
      {
        // only when the brackets enclose all of it: "(a) || (b)" stays
        int d = 0; bool whole = true;
        for (int i = 0; i < inner.Length; i++)
        {
          if (inner[i] == '"') { int e = inner.IndexOf('"', i + 1); if (e < 0) return c; i = e; continue; }
          if (inner[i] == '(') d++; else if (inner[i] == ')') d--;
          if (d == 0 && i < inner.Length - 1) { whole = false; break; }
        }
        if (whole) inner = inner.Substring(1, inner.Length - 2);
      }
      var parts = SplitTopAnd(inner);
      if (parts.Count < 2) return c;
      var negs = new List<string>();
      foreach (var p in parts)
      {
        string n = Negate(p.Trim());
        if (n.StartsWith("!(", StringComparison.Ordinal) || n.Contains(" || ") || n.Contains(" && ") || n.Contains(" ? ")) return c;
        negs.Add(n);
      }
      return string.Join(" || ", negs);
    }

    /// <summary>The negation of a condition: a single comparison flips its operator, !x becomes x.</summary>
    private static string Negate(string c)
    {
      int depth = 0; var ops = new List<(int at, string op)>();
      for (int i = 0; i < c.Length; i++)
      {
        char ch = c[i];
        if (ch == '"') { int e = c.IndexOf('"', i + 1); if (e < 0) break; i = e; continue; }
        if (ch == '(' || ch == '[' || ch == '{') depth++;
        else if (ch == ')' || ch == ']' || ch == '}') depth--;
        else if (depth == 0 && i + 3 < c.Length && c[i] == ' ')
        {
          foreach (var op in new[] { "&&", "||", "==", "!=", "<=", ">=", "<", ">" })
            if (string.CompareOrdinal(c, i + 1, op, 0, op.Length) == 0 && i + 1 + op.Length < c.Length && c[i + 1 + op.Length] == ' ') { ops.Add((i + 1, op)); break; }
        }
      }
      if (ops.Any(o => o.op is "&&" or "||")) return "!(" + c + ")";
      if (ops.Count == 1)
      {
        var (at, op) = ops[0];
        string inv = op switch { "==" => "!=", "!=" => "==", "<=" => ">", ">=" => "<", "<" => ">=", _ => "<=" };
        return c.Substring(0, at) + inv + c.Substring(at + op.Length);
      }
      if (ops.Count == 0 && c.StartsWith("!", StringComparison.Ordinal) && !c.StartsWith("!=", StringComparison.Ordinal))
      {
        string inner = c.Substring(1);
        if (IsPrimaryText(inner)) return inner;
        if (inner.StartsWith("(", StringComparison.Ordinal) && inner.EndsWith(")", StringComparison.Ordinal))
        {
          // only when the parentheses enclose all of it
          int d = 0; bool whole = true;
          for (int i = 0; i < inner.Length; i++)
          {
            if (inner[i] == '(') d++; else if (inner[i] == ')') d--;
            if (d == 0 && i < inner.Length - 1) { whole = false; break; }
          }
          if (whole) return inner.Substring(1, inner.Length - 2);
        }
      }
      return ops.Count == 0 && IsPrimaryText(c) ? "!" + c : "!(" + c + ")";
    }

    /// <summary>
    /// if (c) goto A; B...; A:  ->  if (!c) { B... }   and
    /// if (c) goto A; B...; goto J; A: A...; J:  ->  if (c) { A... } else { B... }
    /// when only that jump reaches A and the code in between stays in its block and has no labels.
    /// </summary>
    private static bool IfGotos(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      static string Paren(string c) => c.Contains(" || ") || c.Contains(" ? ") ? "(" + c + ")" : c;
      bool changed = false;
      // if (a) { if (b) X; }  ->  if (a && b) X;      if (a) { if (b) { ... } }  ->  if (a && b) { ... }
      for (int k = 0; k + 3 < lines.Count; k++)
      {
        var h = System.Text.RegularExpressions.Regex.Match(lines[k], @"^(\s*)if \((.*)\)$");
        if (!h.Success || lines[k + 1].Trim() != "{") continue;
        int ind = h.Groups[1].Value.Length;
        if (Ind(lines[k + 1]) != ind || Ind(lines[k + 2]) != ind + 4) continue;
        var inner = SplitIf(lines[k + 2]);
        if (inner == null) continue;
        string cond = Paren(h.Groups[2].Value) + " && " + Paren(inner.Value.cond);
        if (inner.Value.rest.Length > 0)
        {
          // single-line inner if, the only statement of the block
          if (lines[k + 3].Trim() != "}" || Ind(lines[k + 3]) != ind) continue;
          if (k + 4 < lines.Count && IsElse(lines[k + 4])) continue;
          lines[k] = h.Groups[1].Value + "if (" + cond + ") " + inner.Value.rest;
          lines.RemoveRange(k + 1, 3);
          changed = true; k--;
          continue;
        }
        // braced inner if: its closing brace, then the outer one right after
        if (k + 3 >= lines.Count || lines[k + 3].Trim() != "{" || Ind(lines[k + 3]) != ind + 4) continue;
        int ic = k + 4;
        while (ic < lines.Count && !(lines[ic].Trim().Length > 0 && Ind(lines[ic]) <= ind + 4)) ic++;
        if (ic + 1 >= lines.Count || lines[ic].Trim() != "}" || Ind(lines[ic]) != ind + 4) continue;
        if (lines[ic + 1].Trim() != "}" || Ind(lines[ic + 1]) != ind) continue;
        if (ic + 2 < lines.Count && IsElse(lines[ic + 2])) continue;
        var merged = new List<string> { h.Groups[1].Value + "if (" + cond + ")", h.Groups[1].Value + "{" };
        for (int q = k + 4; q < ic; q++) merged.Add(lines[q].Trim().Length == 0 ? "" : lines[q].Substring(4));
        merged.Add(h.Groups[1].Value + "}");
        lines.RemoveRange(k, ic + 2 - k);
        lines.InsertRange(k, merged);
        changed = true; k--;
      }
      bool anyGoto = false;
      foreach (var l in lines) if (l.Contains("goto L_")) { anyGoto = true; break; }
      if (!anyGoto) return changed;
      // goto B; A: body; B: S; if (c) goto A;  ->  while (c) { body }  /  while (true) { S; if (!c) break; body }
      {
        var refs0 = new Dictionary<string, int>();
        foreach (var l in lines)
          foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(l, @"goto (L_[0-9A-F]+);"))
            refs0[m.Groups[1].Value] = refs0.TryGetValue(m.Groups[1].Value, out int c) ? c + 1 : 1;
        for (int k = 0; k + 3 < lines.Count; k++)
        {
          var g0 = System.Text.RegularExpressions.Regex.Match(lines[k], @"^(\s*)goto (L_[0-9A-F]+);$");
          if (!g0.Success) continue;
          int ind = g0.Groups[1].Value.Length;
          string labelB = g0.Groups[2].Value;
          int a = k + 1; while (a < lines.Count && lines[a].Trim().Length == 0) a++;
          var la = a < lines.Count ? LabelLine.Match(lines[a]) : System.Text.RegularExpressions.Match.Empty;
          if (!la.Success || Ind(lines[a]) != ind - 2) continue;
          string labelA = la.Groups[1].Value;
          if (!refs0.TryGetValue(labelA, out int ra) || ra != 1) continue;
          // body up to label B
          int b = -1; bool ok = true;
          for (int q = a + 1; q < lines.Count; q++)
          {
            string t = lines[q];
            if (t.Trim().Length == 0) continue;
            var lm = LabelLine.Match(t);
            if (lm.Success) { if (lm.Groups[1].Value == labelB && Ind(t) == ind - 2) b = q; else ok = false; break; }
            if (Ind(t) < ind) { ok = false; break; }
          }
          if (!ok || b < 0) continue;
          // S up to the test
          int test = -1;
          for (int q = b + 1; q < lines.Count; q++)
          {
            string t = lines[q];
            if (t.Trim().Length == 0) continue;
            if (LabelLine.IsMatch(t) || Ind(t) < ind) { ok = false; break; }
            var gt = GotoLine.Match(t);
            if (gt.Success && gt.Groups[2].Success && gt.Groups[4].Value == labelA && Ind(t) == ind) { test = q; break; }
          }
          if (!ok || test < 0) continue;
          var body = lines.GetRange(a + 1, b - a - 1);
          var s = lines.GetRange(b + 1, test - b - 1);
          bool hasLoop = body.Concat(s).Any(x => { string t = x.TrimStart(); return t.StartsWith("while (", StringComparison.Ordinal) || t.StartsWith("for (", StringComparison.Ordinal) || t.StartsWith("foreach (", StringComparison.Ordinal) || t == "do"; });
          // a break or continue (also "if (c) break;") that binds to an outer loop now would bind to the new one
          bool leaves = false;
          for (int q = a + 1; q < test && !leaves; q++) leaves = LeavesRange(lines, a + 1, q);
          if (leaves) continue;
          int innerB = body.Count(x => x.Contains("goto " + labelB + ";"));
          if (s.Any(x => x.Contains("goto ")) || (innerB > 0 && hasLoop)) continue;
          if (!refs0.TryGetValue(labelB, out int rb) || rb != 1 + innerB) continue;
          string cond = GotoLine.Match(lines[test]).Groups[3].Value;
          string pad = g0.Groups[1].Value;
          bool sEmpty = s.All(x => x.Trim().Length == 0);
          var outL = new List<string> { pad + (sEmpty ? "while (" + cond + ")" : "while (true)"), pad + "{" };
          if (!sEmpty)
          {
            outL.AddRange(s.Select(x => x.Trim().Length == 0 ? "" : "    " + x));
            outL.Add(pad + "    if (" + Negate(cond) + ") break;");
          }
          outL.AddRange(body.Select(x => x.Trim().Length == 0 ? "" : "    " + x.Replace("goto " + labelB + ";", "continue;")));
          outL.Add(pad + "}");
          lines.RemoveRange(k, test + 1 - k);
          lines.InsertRange(k, outL);
          refs0[labelA] = 0; refs0[labelB] = 0;
          changed = true;
        }
      }
      // if (a) { if (b) goto L; }  ->  if (a && b) goto L;      if (a) { goto L; }  ->  if (a) goto L;
      for (int k = 0; k + 3 < lines.Count; k++)
      {
        var h = System.Text.RegularExpressions.Regex.Match(lines[k], @"^(\s*)if \((.*)\)$");
        if (!h.Success || lines[k + 1].Trim() != "{" || lines[k + 3].Trim() != "}") continue;
        int ind = h.Groups[1].Value.Length;
        if (Ind(lines[k + 1]) != ind || Ind(lines[k + 3]) != ind || Ind(lines[k + 2]) != ind + 4) continue;
        // not the "if" of an if/else
        if (k + 4 < lines.Count && IsElse(lines[k + 4])) continue;
        var g = GotoLine.Match(lines[k + 2]);
        if (!g.Success) continue;
        string cond = g.Groups[2].Success ? Paren(h.Groups[2].Value) + " && " + Paren(g.Groups[3].Value) : h.Groups[2].Value;
        lines[k] = h.Groups[1].Value + "if (" + cond + ") goto " + g.Groups[4].Value + ";";
        lines.RemoveRange(k + 1, 3);
        changed = true;
      }
      // if (c) { S; goto L; } T; L:   (T ends in a jump)  ->  if (!c) { T } S; L:
      for (int k = 0; k + 2 < lines.Count; k++)
      {
        var h = System.Text.RegularExpressions.Regex.Match(lines[k], @"^(\s*)if \((.*)\)$");
        if (!h.Success || lines[k + 1].Trim() != "{") continue;
        int ind = h.Groups[1].Value.Length;
        if (Ind(lines[k + 1]) != ind) continue;
        int close = k + 2;
        while (close < lines.Count && !(lines[close].Trim().Length > 0 && Ind(lines[close]) <= ind)) close++;
        if (close >= lines.Count || lines[close].Trim() != "}" || Ind(lines[close]) != ind) continue;
        if (close + 1 < lines.Count && IsElse(lines[close + 1])) continue;
        int lastS = close - 1; while (lastS > k + 1 && lines[lastS].Trim().Length == 0) lastS--;
        var gm = System.Text.RegularExpressions.Regex.Match(lines[lastS].Trim(), @"^goto (L_[0-9A-F]+);$");
        if (!gm.Success || Ind(lines[lastS]) != ind + 4 || lastS <= k + 2) continue;
        string label = gm.Groups[1].Value;
        // T: statements at ind up to the label, ending in a jump, no labels. T may also end where the enclosing
        // blocks close, when only closing braces stand between it and the label (the jump leaves those blocks).
        int q = close + 1, lab = -1; bool ok = true; int blockEnd = -1;
        for (; q < lines.Count; q++)
        {
          string t = lines[q];
          if (t.Trim().Length == 0) continue;
          var lm = LabelLine.Match(t);
          if (lm.Success) { if (lm.Groups[1].Value == label && Ind(t) == ind - 2) lab = q; else ok = false; break; }
          if (Ind(t) < ind)
          {
            if (t.Trim() != "}") { ok = false; break; }
            // only closing braces up to the label
            int r = q;
            while (r < lines.Count && (lines[r].Trim() == "}" || lines[r].Trim().Length == 0)) r++;
            var lj = r < lines.Count ? LabelLine.Match(lines[r]) : System.Text.RegularExpressions.Match.Empty;
            if (!lj.Success || lj.Groups[1].Value != label) { ok = false; break; }
            // and none of them closes a loop or a switch (a goto out of those is not a fall-through)
            blockEnd = q;
            break;
          }
        }
        if (blockEnd >= 0)
        {
          bool loopy = false;
          for (int bq = blockEnd, depthNeed = ind; bq < lines.Count && lines[bq].Trim() == "}"; bq++)
          {
            int bi = Ind(lines[bq]);
            // find the head of the block this brace closes
            int open = bq - 1; int d = 0;
            for (; open >= 0; open--)
            {
              string ot = lines[open].Trim();
              if (ot == "}" && Ind(lines[open]) == bi) d++;
              else if (ot == "{" && Ind(lines[open]) == bi) { if (d == 0) break; d--; }
            }
            string headText = open > 0 ? lines[open - 1].Trim() : "";
            if (headText.StartsWith("while (", StringComparison.Ordinal) || headText.StartsWith("for", StringComparison.Ordinal) ||
                headText == "do" || headText.StartsWith("switch (", StringComparison.Ordinal)) { loopy = true; break; }
          }
          int lastT2 = blockEnd - 1; while (lastT2 > close && lines[lastT2].Trim().Length == 0) lastT2--;
          bool sHasLabel2 = false;
          for (int s = k + 2; s < lastS; s++) if (LabelLine.IsMatch(lines[s])) { sHasLabel2 = true; break; }
          bool tHasLabel = false;
          for (int s = close + 1; s < blockEnd; s++) if (LabelLine.IsMatch(lines[s])) { tHasLabel = true; break; }
          if (!loopy && lastT2 > close && !sHasLabel2 && !tHasLabel)
          {
            string pad2 = h.Groups[1].Value;
            var o2 = new List<string> { lines[k], lines[k + 1] };
            for (int s = k + 2; s < lastS; s++) o2.Add(lines[s]);
            o2.Add(pad2 + "}"); o2.Add(pad2 + "else"); o2.Add(pad2 + "{");
            for (int t = close + 1; t <= lastT2; t++) o2.Add(lines[t].Trim().Length == 0 ? "" : "    " + lines[t]);
            o2.Add(pad2 + "}");
            lines.RemoveRange(k, lastT2 + 1 - k);
            lines.InsertRange(k, o2);
            // the label goes when nothing else jumps to it
            int left = 0; int labAt = -1;
            for (int z = 0; z < lines.Count; z++)
            {
              if (lines[z].Contains("goto " + label + ";")) left++;
              var lz = LabelLine.Match(lines[z]); if (lz.Success && lz.Groups[1].Value == label) labAt = z;
            }
            if (left == 0 && labAt >= 0) lines.RemoveAt(labAt);
            changed = true;
          }
          continue;
        }
        if (!ok || lab < 0) continue;
        int lastT = lab - 1; while (lastT > close && lines[lastT].Trim().Length == 0) lastT--;
        if (lastT <= close || Ind(lines[lastT]) < ind) continue;
        bool sHasLabel = false;
        for (int s = k + 2; s < lastS; s++) if (LabelLine.IsMatch(lines[s])) { sHasLabel = true; break; }
        if (sHasLabel) continue;
        string pad = h.Groups[1].Value;
        List<string> outL;
        if (IsTerminator(lines[lastT].Trim()) && Ind(lines[lastT]) == ind)
        {
          // T ends in a jump: if (!c) { T } S
          outL = new List<string> { pad + "if (" + Negate(h.Groups[2].Value) + ")", pad + "{" };
          for (int t = close + 1; t <= lastT; t++) outL.Add(lines[t].Trim().Length == 0 ? "" : "    " + lines[t]);
          outL.Add(pad + "}");
          for (int s = k + 2; s < lastS; s++) outL.Add(lines[s].Trim().Length == 0 ? "" : lines[s].Substring(Math.Min(4, Ind(lines[s]))));
        }
        else
        {
          // T falls into L: if (c) { S } else { T }
          outL = new List<string> { lines[k], lines[k + 1] };
          for (int s = k + 2; s < lastS; s++) outL.Add(lines[s]);
          outL.Add(pad + "}"); outL.Add(pad + "else"); outL.Add(pad + "{");
          for (int t = close + 1; t <= lastT; t++) outL.Add(lines[t].Trim().Length == 0 ? "" : "    " + lines[t]);
          outL.Add(pad + "}");
        }
        int refsL = 0;
        foreach (var l in lines) if (l.Contains("goto " + label + ";")) refsL++;
        // the label stays if other jumps use it
        int removeTo = refsL > 1 ? lab : lab + 1;
        lines.RemoveRange(k, removeTo - k);
        lines.InsertRange(k, outL);
        changed = true;
      }
      var refs = new Dictionary<string, int>();
      foreach (var l in lines)
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(l, @"goto (L_[0-9A-F]+);"))
          refs[m.Groups[1].Value] = refs.TryGetValue(m.Groups[1].Value, out int c) ? c + 1 : 1;
      for (int k = 0; k < lines.Count; k++)
      {
        var g = GotoLine.Match(lines[k]);
        if (!g.Success || !g.Groups[2].Success) continue;
        string labelA = g.Groups[4].Value;
        if (!refs.TryGetValue(labelA, out int ra) || ra != 1) continue;
        int ind = g.Groups[1].Value.Length;
        // find A after k, with everything between staying at indentation >= ind and no labels
        int a = -1; bool ok = true;
        for (int q = k + 1; q < lines.Count; q++)
        {
          string t = lines[q];
          if (t.Trim().Length == 0) continue;
          var lm = LabelLine.Match(t);
          if (lm.Success)
          {
            if (lm.Groups[1].Value == labelA && Ind(t) == ind - 2) a = q;
            else ok = false;
            break;
          }
          if (Ind(t) < ind) { ok = false; break; }
        }
        if (!ok || a < 0) continue;
        var between = lines.GetRange(k + 1, a - k - 1);
        while (between.Count > 0 && between[^1].Trim().Length == 0) between.RemoveAt(between.Count - 1);
        if (between.Count == 0) continue;
        string pad = new string(' ', ind);
        List<string> Shift(IEnumerable<string> src) => src.Select(x => x.Trim().Length == 0 ? "" : "    " + x).ToList();
        // if/else: B ends with goto J, and J follows A's block
        var lastB = between[^1];
        var jm = System.Text.RegularExpressions.Regex.Match(lastB.Trim(), @"^goto (L_[0-9A-F]+);$");
        if (jm.Success && Ind(lastB) == ind)
        {
          string labelJ = jm.Groups[1].Value;
          int j = -1; bool ok2 = true;
          for (int q = a + 1; q < lines.Count; q++)
          {
            string t = lines[q];
            if (t.Trim().Length == 0) continue;
            var lm = LabelLine.Match(t);
            if (lm.Success) { if (lm.Groups[1].Value == labelJ && Ind(t) == ind - 2) j = q; else ok2 = false; break; }
            if (Ind(t) < ind) { ok2 = false; break; }
          }
          if (ok2 && j > a + 1)
          {
            var blockA = lines.GetRange(a + 1, j - a - 1);
            while (blockA.Count > 0 && blockA[^1].Trim().Length == 0) blockA.RemoveAt(blockA.Count - 1);
            if (blockA.Count > 0)
            {
              var outL = new List<string> { pad + "if (" + g.Groups[3].Value + ")", pad + "{" };
              outL.AddRange(Shift(blockA));
              outL.Add(pad + "}"); outL.Add(pad + "else"); outL.Add(pad + "{");
              outL.AddRange(Shift(between.Take(between.Count - 1)));
              outL.Add(pad + "}");
              int rj = refs.TryGetValue(labelJ, out int r) ? r : 0;
              bool keepJ = rj > 1;
              lines.RemoveRange(k, (keepJ ? j : j + 1) - k);
              lines.InsertRange(k, outL);
              refs[labelA] = 0; refs[labelJ] = rj - 1;
              changed = true;
              continue;
            }
          }
        }
        // plain skip
        {
          var outL = new List<string> { pad + "if (" + Negate(g.Groups[3].Value) + ")", pad + "{" };
          outL.AddRange(Shift(between));
          outL.Add(pad + "}");
          lines.RemoveRange(k, a + 1 - k);
          lines.InsertRange(k, outL);
          refs[labelA] = 0;
          changed = true;
        }
      }
      return changed;
    }

    private sealed class SwitchArm
    {
      public List<string> Labels = new List<string>();   // "case 1:", "default:"
      public List<string> Body = new List<string>();     // statements, relative indentation 0 = arm body level
    }

    /// <summary>Parses "switch (x) { ... }" starting at <paramref name="at"/>; returns the index of its closing brace.</summary>
    private static int ParseSwitch(List<string> lines, int at, out List<SwitchArm> arms)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      arms = new List<SwitchArm>();
      int ind = Ind(lines[at]);
      if (at + 1 >= lines.Count || lines[at + 1].Trim() != "{" || Ind(lines[at + 1]) != ind) return -1;
      SwitchArm? cur = null;
      for (int k = at + 2; k < lines.Count; k++)
      {
        string l = lines[k];
        if (l.Trim().Length == 0) continue;
        int li = Ind(l);
        if (li == ind && l.Trim() == "}") return k;
        if (li < ind + 4) return -1;
        string t = l.Trim();
        if (li == ind + 4 && (t.StartsWith("case ", StringComparison.Ordinal) || t.StartsWith("default:", StringComparison.Ordinal)))
        {
          if (cur == null || cur.Body.Count > 0) { cur = new SwitchArm(); arms.Add(cur); }
          // "case a: case b: stmt;"  (labels and an inline statement)
          var m = System.Text.RegularExpressions.Regex.Match(t, @"^((?:(?:case [^:]+|default):\s*)+)(.*)$");
          if (!m.Success) return -1;
          foreach (System.Text.RegularExpressions.Match lm in System.Text.RegularExpressions.Regex.Matches(m.Groups[1].Value, @"(case [^:]+|default):"))
            cur.Labels.Add(lm.Value);
          if (m.Groups[2].Value.Length > 0) cur.Body.Add(m.Groups[2].Value);
          continue;
        }
        if (cur == null || li < ind + 8) return -1;
        cur.Body.Add(new string(' ', li - ind - 8) + t);
      }
      return -1;
    }

    private static List<string> PrintSwitch(string head, int ind, List<SwitchArm> arms)
    {
      var o = new List<string> { new string(' ', ind) + head, new string(' ', ind) + "{" };
      foreach (var a in arms)
      {
        foreach (var lb in a.Labels) o.Add(new string(' ', ind + 4) + lb);
        foreach (var b in a.Body) o.Add(b.Length == 0 ? "" : new string(' ', ind + 8) + b);
      }
      o.Add(new string(' ', ind) + "}");
      return o;
    }

    private static readonly System.Text.RegularExpressions.Regex InlineIfGoto =
      new System.Text.RegularExpressions.Regex(@"^(\s*)if \((.*)\) goto (L_[0-9A-F]+);$");

    /// <summary>
    /// Jumps to where the enclosing block falls out to anyway (its end, through closing braces of plain if / else
    /// blocks, reaches the label):
    ///   if (c) goto L; REST }          ->  if (!c) { REST } }
    ///   if (c) { A; goto L; } REST }   ->  if (c) { A } else { REST } }
    /// REST runs to the end of the block and holds no label. Returns true if anything changed.
    /// </summary>
    private static bool SkipToBlockEnd(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      // the line closing the block that contains line i (first line after it with less indentation than ind)
      int BlockEnd(int from, int ind)
      {
        int j = from;
        while (j < lines.Count && (lines[j].Trim().Length == 0 || Ind(lines[j]) >= ind)) j++;
        return j < lines.Count && lines[j].Trim() == "}" && Ind(lines[j]) == ind - 4 ? j : -1;
      }
      bool changed = false;
      for (int i = 0; i < lines.Count; i++)
      {
        string t = lines[i];
        if (!t.Contains("goto L_")) continue;
        var m = InlineIfGoto.Match(t);
        if (m.Success)
        {
          int g = m.Groups[1].Length;
          int j = BlockEnd(i + 1, g);
          if (j < 0 || j == i + 1 || FallsTo(lines, j) != m.Groups[3].Value) continue;
          string pad = m.Groups[1].Value;
          var outL = new List<string> { pad + "if (" + Negate(m.Groups[2].Value) + ")", pad + "{" };
          for (int k = i + 1; k < j; k++) outL.Add(lines[k].Length == 0 ? "" : "    " + lines[k]);
          outL.Add(pad + "}");
          lines.RemoveRange(i, j - i);
          lines.InsertRange(i, outL);
          changed = true;
          continue;
        }
        // goto L as the last statement of an if's then-block (no else after it)
        string tt = t.Trim();
        if (!tt.StartsWith("goto L_", StringComparison.Ordinal) || !tt.EndsWith(";", StringComparison.Ordinal)) continue;
        string label = tt.Substring(5, tt.Length - 6);
        int gi = Ind(t);
        int tc = i + 1;
        while (tc < lines.Count && lines[tc].Trim().Length == 0) tc++;
        if (tc >= lines.Count || lines[tc].Trim() != "}" || Ind(lines[tc]) != gi - 4) continue;
        int ifInd = gi - 4;
        // the then-block's head: the "{" at ifInd above, and the if line above it
        int open = i - 1;
        while (open >= 0 && (lines[open].Trim().Length == 0 || Ind(lines[open]) > ifInd)) open--;
        if (open <= 0 || lines[open].Trim() != "{" || Ind(lines[open]) != ifInd || !lines[open - 1].TrimStart().StartsWith("if (", StringComparison.Ordinal) || Ind(lines[open - 1]) != ifInd) continue;
        int nx = tc + 1;
        while (nx < lines.Count && lines[nx].Trim().Length == 0) nx++;
        if (nx < lines.Count && (lines[nx].Trim() == "else" || lines[nx].TrimStart().StartsWith("else if (", StringComparison.Ordinal))) continue;
        int end = BlockEnd(tc + 1, ifInd);
        if (end < 0 || FallsTo(lines, end) != label) continue;
        string ipad = new string(' ', ifInd);
        var rest = new List<string>();
        for (int k = tc + 1; k < end; k++) rest.Add(lines[k].Length == 0 ? "" : "    " + lines[k]);
        var repl = new List<string> { lines[tc] };
        if (rest.Any(x => x.Trim().Length > 0))
        {
          repl.Add(ipad + "else");
          repl.Add(ipad + "{");
          repl.AddRange(rest);
          repl.Add(ipad + "}");
        }
        // drop the goto, close the then-block, and put REST into the else
        lines.RemoveRange(tc, end - tc);
        lines.InsertRange(tc, repl);
        lines.RemoveAt(i);
        changed = true;
      }
      return changed;
    }

    /// <summary>
    /// A value merged by jumps: a labeled block that only sets stack temporaries and falls into the next label
    /// (L: s0 = 0; J: ...) is copied to each jump to it: goto L  ->  s0 = 0; goto J. Nothing runs between the jump and
    /// L on that path, so the copy does the same. L goes when nothing jumps to it any more; the block stays in place
    /// for the fall-through. Returns true if anything changed.
    /// </summary>
    private static bool ValueSinks(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      var sinks = new Dictionary<string, (List<string> body, string join)>();
      var unreachable = new HashSet<string>();   // sinks nothing falls into: only the jumps reach them
      for (int k = 0; k < lines.Count; k++)
      {
        var m = LabelLine.Match(lines[k]);
        if (!m.Success) continue;
        int li = Ind(lines[k]);
        int pv = k - 1; while (pv >= 0 && lines[pv].Trim().Length == 0) pv--;
        bool noFall = pv >= 0 && Ind(lines[pv]) == li + 2 && IsTerminator(lines[pv].Trim());
        var body = new List<string>();
        int q = k + 1;
        for (; q < lines.Count; q++)
        {
          string t = lines[q].Trim();
          if (t.Length == 0) continue;
          if (Ind(lines[q]) != li + 2 || !SinkAssign.IsMatch(t)) break;
          body.Add(t);
          if (body.Count > 2) break;
        }
        if (body.Count == 0 || body.Count > 2 || q >= lines.Count) continue;
        var j = LabelLine.Match(lines[q]);
        if (!j.Success || Ind(lines[q]) != li) continue;
        sinks[m.Groups[1].Value] = (body, j.Groups[1].Value);
        if (noFall) unreachable.Add(m.Groups[1].Value);
      }
      if (sinks.Count == 0) return false;
      bool changed = false;
      for (int k = 0; k < lines.Count; k++)
      {
        if (!lines[k].Contains("goto L_")) continue;
        var g = GotoLine.Match(lines[k]);
        if (!g.Success || !sinks.TryGetValue(g.Groups[4].Value, out var sink)) continue;
        string pad = g.Groups[1].Value;
        var repl = new List<string>();
        if (!g.Groups[2].Success)
        {
          repl.AddRange(sink.body.Select(b => pad + b));
          repl.Add(pad + "goto " + sink.join + ";");
        }
        else
        {
          repl.Add(pad + "if (" + g.Groups[3].Value + ")");
          repl.Add(pad + "{");
          repl.AddRange(sink.body.Select(b => pad + "    " + b));
          repl.Add(pad + "    goto " + sink.join + ";");
          repl.Add(pad + "}");
        }
        lines.RemoveAt(k);
        lines.InsertRange(k, repl);
        k += repl.Count - 1;
        changed = true;
      }
      if (!changed) return false;
      // a sink nothing falls into and nothing jumps to any more (jumps of other forms, "case 1: goto L;", stay) is
      // dead: label and block go; the others keep their block for the fall-through
      var still = new HashSet<string>();
      foreach (var l in lines)
        if (l.Contains("goto L_"))
          foreach (System.Text.RegularExpressions.Match gm in System.Text.RegularExpressions.Regex.Matches(l, @"goto (L_[0-9A-F]+);")) still.Add(gm.Groups[1].Value);
      for (int k = lines.Count - 1; k >= 0; k--)
      {
        var m = LabelLine.Match(lines[k]);
        if (!m.Success || !unreachable.Contains(m.Groups[1].Value) || still.Contains(m.Groups[1].Value)) continue;
        int e = k + 1;
        while (e < lines.Count && (lines[e].Trim().Length == 0 || !LabelLine.IsMatch(lines[e]))) e++;
        lines.RemoveRange(k, e - k);
      }
      RemoveUnusedLabels(lines);
      return true;
    }

    /// <summary>
    /// The jumps left to a label J further down in the same block (early exits, mostly of inlined functions whose tail
    /// is too long to copy) become breaks out of a block around them:
    ///   S1; ... if (c) goto J; ... goto J; ... Sn;  J:   ->   do { S1; ... if (c) break; ... break; ... Sn; } while (false);
    /// The block starts with the statement that holds the first jump. Refused when a jump sits inside a loop or switch
    /// of the block (its break would leave that), when a break or continue in the block belongs to an enclosing loop
    /// or switch (it would now leave the block), or when a label inside is reached from outside.
    /// </summary>
    private static bool BlockBreaks(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      bool changed = false;
      for (int j = 0; j < lines.Count; j++)
      {
        var lm = LabelLine.Match(lines[j]);
        if (!lm.Success) continue;
        string label = lm.Groups[1].Value;
        int bi = Ind(lines[j]) + 2;
        string jump = "goto " + label + ";";
        // all jumps to J: before it, in its block
        int first = -1; bool ok = true;
        for (int k = 0; k < lines.Count && ok; k++)
        {
          if (!lines[k].Contains(jump)) continue;
          if (k > j) { ok = false; break; }
          if (first < 0) first = k;
        }
        if (!ok || first < 0) continue;
        // the statement at the block's level that holds the first jump
        int s = first;
        while (s > 0 && (Ind(lines[s]) > bi || lines[s].Trim().Length == 0 || lines[s].Trim() == "{" || lines[s].Trim() == "}" || IsElse(lines[s])))
        {
          if (Ind(lines[s]) < bi) break;
          s--;
        }
        if (Ind(lines[s]) != bi || lines[s].Trim() == "}" || IsElse(lines[s]) || LabelLine.IsMatch(lines[s])) continue;
        // everything up to J stays in the block; no other label inside is reached from outside
        var inner = new HashSet<string>();
        for (int k = s; k < j && ok; k++)
        {
          string t = lines[k].Trim();
          if (t.Length == 0) continue;
          var il = LabelLine.Match(lines[k]);
          if (il.Success) { if (Ind(lines[k]) < bi - 2) ok = false; else inner.Add(il.Groups[1].Value); continue; }
          if (Ind(lines[k]) < bi) ok = false;
        }
        if (!ok) continue;
        if (inner.Count > 0)
          for (int k = 0; k < lines.Count && ok; k++)
          {
            if (k >= s && k < j) continue;
            foreach (System.Text.RegularExpressions.Match gm in System.Text.RegularExpressions.Regex.Matches(lines[k], @"goto (L_[0-9A-F]+);"))
              if (inner.Contains(gm.Groups[1].Value)) ok = false;
          }
        if (!ok) continue;
        // breaks and continues keep their loops; the jumps are not inside a loop or switch of the block
        var region = lines.GetRange(s, j - s);
        for (int k = 0; k < region.Count && ok; k++)
        {
          if (LeavesRange(lines, s, s + k)) ok = false;
          else if (region[k].Contains(jump) && InsideLoopOrSwitch(region, k)) ok = false;
        }
        if (!ok) continue;
        string pad = new string(' ', bi);
        var outL = new List<string> { pad + "do", pad + "{" };
        foreach (var l in region)
        {
          string x = l.Replace(jump, "break;");
          outL.Add(x.Trim().Length == 0 ? "" : "    " + x);
        }
        outL.Add(pad + "} while (false);");
        lines.RemoveRange(s, j - s + 1);   // the label goes: nothing else jumps to it
        lines.InsertRange(s, outL);
        changed = true;
        j = s + outL.Count - 1;
      }
      return changed;
    }

    /// <summary>
    /// Locals set once from a named native get a name from it, with their number kept:
    /// local80 = ENTITY::GET_ENTITY_COORDS(...)  ->  coords80; local77[2] = SCRIPT::_GET_PED_BY_NAME(...)  ->  ped77.
    /// A two-slot value (a handle) passed as "local77, local78" is one argument then: ped77 (when the second slot is
    /// used nowhere else).
    /// </summary>
    private static void NameLocals(List<string> lines) => ForEachFunction(lines, NameLocalsIn);

    /// <summary>Runs <paramref name="pass"/> on each function of the text ("// name @ offset" headers) on its own.</summary>
    private static void ForEachFunction(List<string> lines, Action<List<string>> pass)
    {
      var starts = new List<int>();
      for (int i = 0; i < lines.Count; i++)
        if (lines[i].StartsWith("// ", StringComparison.Ordinal) && lines[i].Contains(" @ ")) starts.Add(i);
      if (starts.Count <= 1) { pass(lines); return; }
      var result = new List<string>(lines.Count);
      if (starts[0] > 0) result.AddRange(lines.GetRange(0, starts[0]));
      for (int k = 0; k < starts.Count; k++)
      {
        int end = k + 1 < starts.Count ? starts[k + 1] : lines.Count;
        var part = lines.GetRange(starts[k], end - starts[k]);
        pass(part);
        result.AddRange(part);
      }
      lines.Clear();
      lines.AddRange(result);
    }

    /// <summary>
    /// if (c) { } else { X }  ->  if (!c) { X }   and   if (c) { } else if (d) ...  ->  if (!c) { if (d) ... }.
    /// Returns true if anything changed.
    /// </summary>
    private static bool EmptyThen(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      bool changed = false;
      for (int k = 0; k + 3 < lines.Count; k++)
      {
        string t = lines[k].TrimStart();
        if (!t.StartsWith("if (", StringComparison.Ordinal) || !t.EndsWith(")", StringComparison.Ordinal)) continue;
        int ind = Ind(lines[k]);
        if (lines[k + 1].Trim() != "{" || lines[k + 2].Trim() != "}" || Ind(lines[k + 1]) != ind || Ind(lines[k + 2]) != ind) continue;
        var sp = SplitIf(t);
        if (sp == null || sp.Value.rest.Length > 0) continue;
        string pad = new string(' ', ind);
        string nc = Negate(sp.Value.cond);
        if (lines[k + 3].Trim() == "else" && Ind(lines[k + 3]) == ind)
        {
          // if (c) { } else { X }  ->  if (!c) { X }
          lines[k] = pad + "if (" + nc + ")";
          lines.RemoveRange(k + 1, 3);
          changed = true;
          continue;
        }
        if (lines[k + 3].TrimStart().StartsWith("else if (", StringComparison.Ordinal) && Ind(lines[k + 3]) == ind)
        {
          // the rest of the chain: else if / else blocks at this indentation
          int e = k + 3;
          while (e < lines.Count && IsElse(lines[e]) && Ind(lines[e]) == ind)
          {
            int b = e + 1;
            if (b >= lines.Count || lines[b].Trim() != "{" || Ind(lines[b]) != ind) { e = -1; break; }
            int c = b + 1;
            while (c < lines.Count && !(lines[c].Trim() == "}" && Ind(lines[c]) == ind)) c++;
            if (c >= lines.Count) { e = -1; break; }
            e = c + 1;
          }
          if (e < 0) continue;
          var chain = lines.GetRange(k + 3, e - (k + 3));
          chain[0] = chain[0].Substring(0, ind) + chain[0].TrimStart().Substring(5);   // "else if (d)" -> "if (d)"
          var outL = new List<string> { pad + "if (" + nc + ")", pad + "{" };
          outL.AddRange(chain.Select(x => x.Trim().Length == 0 ? "" : "    " + x));
          outL.Add(pad + "}");
          lines.RemoveRange(k, e - k);
          lines.InsertRange(k, outL);
          changed = true;
        }
      }
      return changed;
    }

    /// <summary>
    /// An if whose test compares two number literals (if (-1.0f < 0), the compiler's leftover of a constant check):
    /// the branch that runs stays, the other goes. Only for if { } and if { } else { } with plain blocks.
    /// </summary>
    private static bool ConstantIfs(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      bool changed = false;
      for (int k = 0; k + 2 < lines.Count; k++)
      {
        var m = ConstCompare.Match(lines[k]);
        if (!m.Success || lines[k].TrimStart().StartsWith("else", StringComparison.Ordinal)) continue;
        int ind = m.Groups[1].Length;
        if (!TryNumber(m.Groups[2].Value, out double a) || !TryNumber(m.Groups[4].Value, out double b)) continue;
        bool v = m.Groups[3].Value switch { "<" => a < b, "<=" => a <= b, ">" => a > b, ">=" => a >= b, "==" => a == b, _ => a != b };
        if (lines[k + 1].Trim() != "{" || Ind(lines[k + 1]) != ind) continue;
        int c = k + 2;
        while (c < lines.Count && !(lines[c].Trim() == "}" && Ind(lines[c]) == ind)) c++;
        if (c >= lines.Count) continue;
        var then = lines.GetRange(k + 2, c - k - 2);
        int end = c + 1;
        List<string>? els = null;
        if (end < lines.Count && IsElse(lines[end]) && Ind(lines[end]) == ind)
        {
          if (lines[end].Trim() != "else" || end + 1 >= lines.Count || lines[end + 1].Trim() != "{") continue;
          int ec = end + 2;
          while (ec < lines.Count && !(lines[ec].Trim() == "}" && Ind(lines[ec]) == ind)) ec++;
          if (ec >= lines.Count) continue;
          els = lines.GetRange(end + 2, ec - end - 2);
          end = ec + 1;
        }
        var keep = v ? then : els ?? new List<string>();
        // labels inside a dropped branch could be jumped to: leave those alone
        var dropped = v ? els : then;
        if (dropped != null && dropped.Any(x => LabelLine.IsMatch(x))) continue;
        var outL = keep.Select(x => x.Trim().Length == 0 ? "" : x.Substring(Math.Min(4, Ind(x)))).ToList();
        lines.RemoveRange(k, end - k);
        lines.InsertRange(k, outL);
        changed = true;
        k--;
      }
      return changed;
    }

    private static readonly System.Text.RegularExpressions.Regex ConstCompare =
      // decimal literals only: a hex constant may be a signed value printed unsigned (0xFFFFFFFF = -1)
      new System.Text.RegularExpressions.Regex(@"^(\s*)if \((-?\d+(?:\.\d+)?f?) (<|<=|>|>=|==|!=) (-?\d+(?:\.\d+)?f?)\)$");

    private static bool TryNumber(string s, out double v)
    {
      bool neg = s.StartsWith("-", StringComparison.Ordinal);
      string t = neg ? s.Substring(1) : s;
      bool ok;
      if (t.StartsWith("0x", StringComparison.Ordinal)) { ok = long.TryParse(t.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long l); v = l; }
      else ok = double.TryParse(t.TrimEnd('f'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
      if (neg) v = -v;
      return ok;
    }

    /// <summary>
    /// A local written once from a plain value (no call, no increment, no assignment inside) and never read again goes:
    /// local27 = arg0->q_8;  (the compiler's copy of a value an inlined property used).
    /// </summary>
    private static void DeadCopies(List<string> lines)
    {
      string all = string.Join("\n", lines);
      var covered = CoveredSlots(all);
      for (int i = lines.Count - 1; i >= 0; i--)
      {
        var m = DeadCopy.Match(lines[i]);
        if (!m.Success) continue;
        string v = m.Groups[1].Value, e = m.Groups[2].Value;
        if (e.Contains('(') || e.Contains("++") || e.Contains("--") || e.Contains(" = ") || e.Contains('?')) continue;
        if (covered.Contains(int.Parse(v.Substring(5), CultureInfo.InvariantCulture))) continue;
        if (System.Text.RegularExpressions.Regex.Matches(all, @"\b" + v + @"\b").Count != 1) continue;
        lines.RemoveAt(i);
      }
    }

    /// <summary>
    /// Locals that may be read or written as part of a larger value: inside "localA[n]" (A &lt; N &lt; A + n), or up to
    /// seven slots after a local used as a struct (localA.m_8) or whose address is taken (&amp;localA).
    /// </summary>
    private static HashSet<int> CoveredSlots(string all)
    {
      var set = new HashSet<int>();
      foreach (System.Text.RegularExpressions.Match m in SlotRange.Matches(all))
      {
        int a = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), n = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        for (int k = a + 1; k < a + n; k++) set.Add(k);
      }
      foreach (System.Text.RegularExpressions.Match m in SlotWhole.Matches(all))
      {
        int a = int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, CultureInfo.InvariantCulture);
        for (int k = a + 1; k <= a + 7; k++) set.Add(k);
      }
      return set;
    }

    private static readonly System.Text.RegularExpressions.Regex SlotRange =
      new System.Text.RegularExpressions.Regex(@"\blocal(\d+)\[(\d+)\]");
    private static readonly System.Text.RegularExpressions.Regex SlotWhole =
      new System.Text.RegularExpressions.Regex(@"(?:&local(\d+)\b|\blocal(\d+)\.)");

    /// <summary>
    /// Statements right after a return / goto / break / continue in the same block never run (the compiler's
    /// leftovers, or a branch folded away): they go, up to the block's end. Stops at labels, case labels and comments
    /// (a "// unreachable" block stays as it is), and at anything nested (only plain statements go).
    /// </summary>
    private static void DropAfterJumps(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      for (int k = 0; k < lines.Count; k++)
      {
        string t = lines[k].Trim();
        if (!IsTerminator(t) || t.StartsWith("if (", StringComparison.Ordinal)) continue;
        int ind = Ind(lines[k]);
        int q = k + 1;
        while (q < lines.Count)
        {
          string u = lines[q].Trim();
          if (u.Length == 0) { q++; continue; }
          if (Ind(lines[q]) != ind || LabelLine.IsMatch(lines[q]) || u == "}" || u == "{" || u.StartsWith("//", StringComparison.Ordinal) ||
              u.StartsWith("case ", StringComparison.Ordinal) || u.StartsWith("default:", StringComparison.Ordinal) ||
              !u.EndsWith(";", StringComparison.Ordinal) || u.StartsWith("} while", StringComparison.Ordinal)) break;
          q++;
        }
        // only when the block ends right there (nothing nested or labeled was skipped)
        if (q == k + 1 || q >= lines.Count || lines[q].Trim() != "}" || Ind(lines[q]) >= ind) continue;
        lines.RemoveRange(k + 1, q - k - 1);
      }
    }

    private static readonly System.Text.RegularExpressions.Regex DeadCopy =
      new System.Text.RegularExpressions.Regex(@"^\s*(local\d+) = (.+);$");

    private static void NameLocalsIn(List<string> lines)
    {
      var defCount = new Dictionary<string, int>(StringComparer.Ordinal);
      var fromCall = new Dictionary<string, (string name, int slots)>(StringComparer.Ordinal);
      foreach (var l in lines)
      {
        if (!l.Contains("local")) continue;
        // every write to a local (also of a part of it, an increment, or its address handed out) counts
        foreach (System.Text.RegularExpressions.Match d in LocalDef.Matches(l))
        {
          string v = d.Groups[1].Success ? d.Groups[1].Value : d.Groups[2].Success ? d.Groups[2].Value : d.Groups[3].Value;
          defCount[v] = (defCount.TryGetValue(v, out int c) ? c : 0) + (d.Groups[3].Success ? 99 : 1);
        }
        var call = CallDef.Match(l);
        if (call.Success)
        {
          string? n = NameFromNative(call.Groups[3].Value);
          if (n != null) fromCall[call.Groups[1].Value] = (n, call.Groups[2].Success ? int.Parse(call.Groups[2].Value, CultureInfo.InvariantCulture) : 1);
        }
      }
      if (fromCall.Count == 0) return;
      string all = string.Join("\n", lines);
      var covered = CoveredSlots(all);
      var rename = new Dictionary<string, string>(StringComparer.Ordinal);
      foreach (var kv in fromCall)
      {
        if (defCount[kv.Key] != 1 || covered.Contains(int.Parse(kv.Key.Substring(5), CultureInfo.InvariantCulture))) continue;
        int num = int.Parse(kv.Key.Substring(5), CultureInfo.InvariantCulture);
        rename[kv.Key] = kv.Value.name + num.ToString(CultureInfo.InvariantCulture);
        // the second slot of a two-slot value: "localA, localB" -> "name" when localB is used nowhere else
        if (kv.Value.slots == 2)
        {
          string second = "local" + (num + 1).ToString(CultureInfo.InvariantCulture);
          int alone = System.Text.RegularExpressions.Regex.Matches(all, @"\b" + second + @"\b").Count;
          int paired = System.Text.RegularExpressions.Regex.Matches(all, @"\b" + kv.Key + ", " + second + @"\b").Count;
          if (alone > 0 && alone == paired && !defCount.ContainsKey(second))
            for (int i = 0; i < lines.Count; i++)
              if (lines[i].Contains(second))
                lines[i] = System.Text.RegularExpressions.Regex.Replace(lines[i], @"\b" + kv.Key + ", " + second + @"\b", kv.Key);
        }
      }
      if (rename.Count == 0) return;
      for (int i = 0; i < lines.Count; i++)
      {
        if (!lines[i].Contains("local")) continue;
        lines[i] = LocalRef.Replace(lines[i], m => rename.TryGetValue(m.Value, out var r) ? r : m.Value);
      }
    }

    /// <summary>
    /// A local's name from the native that sets it: GET_ENTITY_COORDS -> coords, _GET_PED_BY_NAME -> ped,
    /// PLAYER_PED_ID -> playerPed, IS_ENTITY_DEAD -> isEntityDead. Null for natives without a name.
    /// </summary>
    private static string? NameFromNative(string callee)
    {
      int ns = callee.IndexOf("::", StringComparison.Ordinal);
      if (ns < 0) return callee == "vec3" ? "vec" : callee == "joaat" ? "hash" : null;
      string n = callee.Substring(ns + 2).TrimStart('_');
      if (n.StartsWith("0x", StringComparison.Ordinal) || n.Length == 0) return null;
      if (KnownLocalNames.TryGetValue(n, out var known)) return known;
      if (n.StartsWith("GET_", StringComparison.Ordinal)) n = n.Substring(4);
      else if (n.StartsWith("CREATE_", StringComparison.Ordinal)) n = n.Substring(7);
      foreach (var suffix in new[] { "_BY_NAME", "_BY_HASH", "_INDEX", "_ID" })
        if (n.EndsWith(suffix, StringComparison.Ordinal) && n.Length > suffix.Length) n = n.Substring(0, n.Length - suffix.Length);
      var parts = n.ToLowerInvariant().Split('_', StringSplitOptions.RemoveEmptyEntries);
      if (parts.Length == 0 || parts.Length > 4) return null;
      var sb = new StringBuilder(parts[0]);
      for (int i = 1; i < parts.Length; i++) sb.Append(char.ToUpperInvariant(parts[i][0])).Append(parts[i], 1, parts[i].Length - 1);
      string name = sb.ToString();
      return char.IsLetter(name[0]) ? name : null;
    }

    private static readonly Dictionary<string, string> KnownLocalNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
      ["GET_PED_BY_NAME"] = "ped", ["GET_PERSCHAR_PED_BY_NAME"] = "ped", ["PLAYER_PED_ID"] = "playerPed",
      ["GET_VEHICLE_BY_NAME"] = "vehicle", ["GET_VEHICLE_PED_IS_IN"] = "vehicle", ["GET_ENTITY_COORDS"] = "coords",
      ["GET_PROP_BY_NAME"] = "prop", ["GET_VOLUME_BY_NAME"] = "volume", ["GET_AREA_BY_NAME"] = "area",
      ["GET_LIST_BY_NAME"] = "list", ["GET_SCRIPT_TASK_STATUS"] = "taskStatus", ["GET_HASH_OF_THREAD"] = "threadHash",
      ["GET_TYPE_HANDLE"] = "typeHandle", ["GET_ENTITY_MODEL"] = "model",
    };

    // a write: "local5 = ", "local5[2] = ", "local5.m_0 |= ", "local5++" (group 1), "++local5" (group 2), "&local5" (group 3)
    private static readonly System.Text.RegularExpressions.Regex LocalDef =
      new System.Text.RegularExpressions.Regex(@"\b(local\d+)(?:\[\d+\]|\.\w+)*\s*(?:=(?!=)|\+=|-=|\*=|/=|%=|\|=|&=|\^=|<<=|>>=|\+\+|--)|(?:\+\+|--)(local\d+)\b|&(local\d+)\b");
    private static readonly System.Text.RegularExpressions.Regex CallDef =
      new System.Text.RegularExpressions.Regex(@"^\s*(local\d+)(?:\[(\d+)\])? = ([A-Za-z_][\w]*(?:::[A-Za-z_][\w]*)?)\(");
    private static readonly System.Text.RegularExpressions.Regex LocalRef =
      new System.Text.RegularExpressions.Regex(@"\blocal\d+\b");

    private static readonly System.Text.RegularExpressions.Regex HashTreeNode =
      new System.Text.RegularExpressions.Regex(@"^if \(\w+ (?:<=|!=|==) (?:-?0x[0-9A-F]+|-?\d+|joaat\(""[^""]*""\))(?: && \w+ != (?:-?0x[0-9A-F]+|-?\d+|joaat\(""[^""]*""\)))*\)$");

    private static readonly System.Text.RegularExpressions.Regex SinkAssign =
      new System.Text.RegularExpressions.Regex(@"^s\d+ = [^;]*;$");

    /// <summary>
    /// if (a) { ... goto J; ... } [else ...]  S;  J:    (S: up to three plain statements; J may also be where the
    /// blocks after S fall to)  ->  S copied to the end of every branch that does not end in a jump (with an else for
    /// it when there was none), and removed after the chain. Every path runs S as before; the jumps to J then stand at
    /// the end of their branches, where IfGotos and SkipToBlockEnd turn them into if/else. Returns true if anything
    /// changed.
    /// </summary>
    private static bool SinkTail(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      static bool Plain(string t) =>
        t.EndsWith(";", StringComparison.Ordinal) && t.Length <= 260 && !t.Contains("goto ") &&
        !t.StartsWith("if (", StringComparison.Ordinal) && !t.StartsWith("return", StringComparison.Ordinal) &&
        t != "break;" && t != "continue;" && !t.StartsWith("case ", StringComparison.Ordinal) &&
        !t.StartsWith("default:", StringComparison.Ordinal) && !t.StartsWith("} while", StringComparison.Ordinal) &&
        !t.StartsWith("while (", StringComparison.Ordinal) && !t.StartsWith("for (", StringComparison.Ordinal) &&
        !t.StartsWith("//", StringComparison.Ordinal);
      // the "{" that the brace at c closes (same indentation)
      int Open(int c)
      {
        int bi = Ind(lines[c]), d = 0;
        for (int o = c - 1; o >= 0; o--)
        {
          if (Ind(lines[o]) != bi) continue;
          string ot = lines[o].Trim();
          if (ot == "}" || ot.StartsWith("} while", StringComparison.Ordinal)) d++;
          else if (ot == "{") { if (d == 0) return o; d--; }
        }
        return -1;
      }
      bool changed = false;
      for (int c = 0, guard = 0; c < lines.Count && guard < 5000; c++)
      {
        if (lines[c].Trim() != "}") continue;
        int ind = Ind(lines[c]);
        int n = c + 1; while (n < lines.Count && lines[n].Trim().Length == 0) n++;
        if (n >= lines.Count) continue;
        string nt = lines[n].Trim();
        if (nt == "else" || nt.StartsWith("else if (", StringComparison.Ordinal)) continue;
        // S: up to three plain statements, or up to eight ending in a return (nothing after it runs then)
        var s = new List<int>();
        int q = n;
        bool returns = false;
        for (; q < lines.Count; q++)
        {
          string t = lines[q].Trim();
          if (t.Length == 0) continue;
          if (Ind(lines[q]) != ind) break;
          if (t.StartsWith("return", StringComparison.Ordinal) && t.EndsWith(";", StringComparison.Ordinal) && t.Length <= 260)
          {
            s.Add(q); q++; returns = true;
            while (q < lines.Count && lines[q].Trim().Length == 0) q++;
            break;
          }
          if (!Plain(t)) break;
          s.Add(q);
          if (s.Count > 8) break;
        }
        if (s.Count == 0 || s.Count > (returns ? 8 : 3) || q >= lines.Count) continue;
        // J after S
        string? join = null;
        var lm = LabelLine.Match(lines[q]);
        if (lm.Success && Ind(lines[q]) == ind - 2) join = lm.Groups[1].Value;
        else if (lines[q].Trim() == "}" && Ind(lines[q]) < ind) join = FallsTo(lines, q);
        if (join == null) continue;
        // the if-chain that ends at c
        var branches = new List<(int open, int close)>();
        int close = c, start = -1; bool hasElse = false, ok = true;
        while (true)
        {
          int open = Open(close);
          if (open < 1 || Ind(lines[open - 1]) != ind) { ok = false; break; }
          string head = lines[open - 1].Trim();
          branches.Insert(0, (open, close));
          if (branches.Count == 1) hasElse = head == "else";
          if (head.StartsWith("if (", StringComparison.Ordinal)) { start = open - 1; break; }
          if (head != "else" && !head.StartsWith("else if (", StringComparison.Ordinal)) { ok = false; break; }
          int p = open - 2; while (p >= 0 && lines[p].Trim().Length == 0) p--;
          if (p < 0 || lines[p].Trim() != "}" || Ind(lines[p]) != ind) { ok = false; break; }
          close = p;
        }
        if (!ok || branches.Count > (returns ? 3 : 12)) continue;
        // a node of a hash switch's search tree (if (v <= K) / if (v != K) without else): HashSwitches rebuilds those
        // into a switch and must find them as they are
        if (branches.Count == 1 && !hasElse && HashTreeNode.IsMatch(lines[start].Trim())) continue;
        bool jumps = false;
        for (int z = start; z < c && !jumps; z++) jumps = lines[z].Contains("goto " + join + ";");
        if (!jumps) continue;
        var sText = s.Select(i => lines[i].Trim()).ToList();
        string pad = new string(' ', ind), inner = new string(' ', ind + 4);
        for (int i = s.Count - 1; i >= 0; i--) lines.RemoveAt(s[i]);
        if (!hasElse)
        {
          var e = new List<string> { pad + "else", pad + "{" };
          e.AddRange(sText.Select(x => inner + x));
          e.Add(pad + "}");
          lines.InsertRange(c + 1, e);
        }
        for (int b = branches.Count - 1; b >= 0; b--)
        {
          var (open, cl) = branches[b];
          int last = cl - 1; while (last > open && lines[last].Trim().Length == 0) last--;
          if (last > open && Ind(lines[last]) == ind + 4 && IsTerminator(lines[last].Trim())) continue;
          lines.InsertRange(cl, sText.Select(x => inner + x));
        }
        changed = true;
        guard++;
        c = start - 1;   // the copies may end inner chains the same way
      }
      return changed;
    }

    /// <summary>
    /// A search loop: loop { ... sN = x; goto J; ... }  sN = V;  J:   (V a constant, sN used nowhere else in the
    /// loop, the jumps not inside an inner loop or switch)  ->  sN = V; loop { ... sN = x; break; ... }  J:
    /// Leaving the loop any other way still finds V in sN, as before. Returns true if anything changed.
    /// </summary>
    private static bool LoopValueBreak(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      bool changed = false;
      for (int c = 0; c < lines.Count; c++)
      {
        string ct = lines[c].Trim();
        if (ct != "}" && !(ct.StartsWith("} while (", StringComparison.Ordinal) && ct.EndsWith(");", StringComparison.Ordinal))) continue;
        int ind = Ind(lines[c]);
        // the loop's head
        int open = -1, d = 0;
        for (int o = c - 1; o >= 0; o--)
        {
          if (Ind(lines[o]) != ind) continue;
          string ot = lines[o].Trim();
          if (ot == "}" || ot.StartsWith("} while", StringComparison.Ordinal)) d++;
          else if (ot == "{") { if (d == 0) { open = o; break; } d--; }
        }
        if (open < 1 || Ind(lines[open - 1]) != ind) continue;
        string head = lines[open - 1].Trim();
        bool isDo = head == "do";
        if (isDo != ct.StartsWith("} while", StringComparison.Ordinal)) continue;
        if (!isDo && !head.StartsWith("while (", StringComparison.Ordinal) && !head.StartsWith("for (", StringComparison.Ordinal) &&
            !head.StartsWith("foreach (", StringComparison.Ordinal)) continue;
        // sN = V; after it, then J
        int n = c + 1; while (n < lines.Count && lines[n].Trim().Length == 0) n++;
        if (n >= lines.Count || Ind(lines[n]) != ind) continue;
        var dv = DefaultValue.Match(lines[n].Trim());
        if (!dv.Success) continue;
        string v = dv.Groups[1].Value;
        int q = n + 1; while (q < lines.Count && lines[q].Trim().Length == 0) q++;
        if (q >= lines.Count) continue;
        string? join = null;
        var lm = LabelLine.Match(lines[q]);
        if (lm.Success && Ind(lines[q]) == ind - 2) join = lm.Groups[1].Value;
        else if (lines[q].Trim() == "}" && Ind(lines[q]) < ind) join = FallsTo(lines, q);
        if (join == null) continue;
        // the jumps to J in the loop: each right after sN = ...;, bound to this loop; sN nowhere else
        var body = lines.GetRange(open + 1, c - open - 1);
        var vRe = new System.Text.RegularExpressions.Regex(@"\b" + v + @"\b");
        if (vRe.IsMatch(head) || vRe.IsMatch(ct)) continue;
        var sites = new List<int>();
        bool ok = true;
        for (int k = 0; k < body.Count && ok; k++)
        {
          string t = body[k].Trim();
          if (t == "goto " + join + ";")
          {
            int p = k - 1; while (p >= 0 && body[p].Trim().Length == 0) p--;
            ok = p >= 0 && Ind(body[p]) == Ind(body[k]) && body[p].Trim().StartsWith(v + " = ", StringComparison.Ordinal) &&
                 !InsideLoopOrSwitch(body, k);
            sites.Add(k);
            continue;
          }
          if (t.Contains("goto " + join + ";")) { ok = false; break; }   // a conditional jump: no value set before it
          if (!vRe.IsMatch(t)) continue;
          // sN only as the value set right before such a jump
          int nx = k + 1; while (nx < body.Count && body[nx].Trim().Length == 0) nx++;
          ok = t.StartsWith(v + " = ", StringComparison.Ordinal) && !vRe.IsMatch(t.Substring(v.Length + 3)) &&
               nx < body.Count && body[nx].Trim() == "goto " + join + ";";
        }
        if (!ok || sites.Count == 0) continue;
        foreach (int k in sites) lines[open + 1 + k] = lines[open + 1 + k].Replace("goto " + join + ";", "break;");
        string def = lines[n];
        lines.RemoveAt(n);
        lines.Insert(open - 1, def);
        changed = true;
        c++;   // the inserted line shifted the loop down by one
      }
      return changed;
    }

    private static readonly System.Text.RegularExpressions.Regex DefaultValue =
      new System.Text.RegularExpressions.Regex(@"^(s\d+) = (?:-?0x[0-9A-F]+|-?\d+(?:\.\d+)?f?|null|true|false);$");

    /// <summary>
    /// if (c) { x = a; } else { x = b; }  ->  x = c ? a : b;   (x = c; / x = !c; for 1 and 0 when c is a truth value).
    /// Only for stack temporaries and locals, so nested chains become nested ?:. Returns true if anything changed.
    /// </summary>
    private static bool AssignChoices(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      bool changed = false;
      for (int k = 0; k + 7 < lines.Count; k++)
      {
        var h = System.Text.RegularExpressions.Regex.Match(lines[k], @"^(\s*)(?:else )?if \((.*)\)$");
        if (!h.Success || lines[k].TrimStart().StartsWith("else", StringComparison.Ordinal)) continue;
        int ind = h.Groups[1].Value.Length;
        if (lines[k + 1].Trim() != "{" || lines[k + 3].Trim() != "}" || lines[k + 4].Trim() != "else" ||
            lines[k + 5].Trim() != "{" || lines[k + 7].Trim() != "}") continue;
        if (Ind(lines[k + 1]) != ind || Ind(lines[k + 3]) != ind || Ind(lines[k + 4]) != ind || Ind(lines[k + 5]) != ind ||
            Ind(lines[k + 7]) != ind || Ind(lines[k + 2]) != ind + 4 || Ind(lines[k + 6]) != ind + 4) continue;
        var a = ChoiceAssign.Match(lines[k + 2].Trim());
        var b = ChoiceAssign.Match(lines[k + 6].Trim());
        if (!a.Success || !b.Success || a.Groups[1].Value != b.Groups[1].Value) continue;
        string x = a.Groups[1].Value, va = a.Groups[2].Value, vb = b.Groups[2].Value, c = DeMorgan(h.Groups[2].Value);
        if (va.Contains(" = ") || vb.Contains(" = ")) continue;
        string text;
        if (va == "1" && vb == "0" && IsBoolText(c)) text = c;
        else if (va == "0" && vb == "1" && IsBoolText(c))
        {
          // !f() is 0 or 1, f() itself need not be
          string n = NotText(c);
          text = IsBoolText(n) ? n : BoolValue(n);
        }
        else
        {
          // a negated test reads better turned round, and a nested choice then stands in the else part, where it
          // needs no brackets: a == 1 ? x : a == 2 ? y : z
          var ne = System.Text.RegularExpressions.Regex.Match(c, @"^([^&|?!=<>()]+|[\w.\[\]>-]+(?:\([^()]*\))?) != ([^&|?!=<>]+)$");
          if (ne.Success)
          {
            c = ne.Groups[1].Value + " == " + ne.Groups[2].Value;
            (va, vb) = (vb, va);
          }
          else if (c.StartsWith("!", StringComparison.Ordinal) && !c.StartsWith("!(", StringComparison.Ordinal) && IsPrimaryText(c.Substring(1)))
          {
            c = c.Substring(1);
            (va, vb) = (vb, va);
          }
          string cc = c.Contains(" ? ") || c.Contains(" = ") || c.Contains(" || ") ? "(" + c + ")" : c;
          string aa = va.Contains(" ? ") ? "(" + va + ")" : va;
          text = cc + " ? " + aa + " : " + vb;
        }
        if (text.Length > 240) continue;
        lines[k] = h.Groups[1].Value + x + " = " + text + ";";
        lines.RemoveRange(k + 1, 7);
        changed = true;
        k = Math.Max(-1, k - 9);   // an enclosing if/else may match now
      }
      return changed;
    }

    private static readonly System.Text.RegularExpressions.Regex ChoiceAssign =
      new System.Text.RegularExpressions.Regex(@"^((?:s|local)\d+) = (.+);$");

    /// <summary>
    /// Jumps out of a loop: to where the loop is left (the label its exit falls to) -> break; to the end of its body
    /// -> continue. A switch between the jump and the loop would take the break, another loop either; a switch does
    /// not take a continue. Returns true if anything changed.
    /// </summary>
    private static bool LoopJumps(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      bool changed = false;
      for (int i = 0; i < lines.Count; i++)
      {
        string t = lines[i];
        int gp = t.IndexOf("goto L_", StringComparison.Ordinal);
        if (gp < 0) continue;
        string tt = t.Trim();
        var gm = System.Text.RegularExpressions.Regex.Match(tt, @"^(?:if \(.*\) )?goto (L_[0-9A-F]+);$");
        if (!gm.Success) continue;
        string label = gm.Groups[1].Value;
        // the enclosing heads, innermost first
        int cur = Ind(t), loop = -1; bool switchBetween = false;
        for (int j = i - 1; j >= 0 && cur > 0; j--)
        {
          string jt = lines[j].Trim();
          if (jt.Length == 0) continue;
          int ij = Ind(lines[j]);
          if (ij >= cur) continue;
          if (jt == "{") { cur = ij + 1; continue; }
          if (jt.StartsWith("switch (", StringComparison.Ordinal)) { switchBetween = true; cur = ij; continue; }
          if (IsLoopOrSwitchHead(jt)) { loop = j; break; }
          if (LabelLine.IsMatch(lines[j])) continue;   // a label at the body's level is not a head
          cur = ij;
        }
        if (loop < 0) continue;
        int hi = Ind(lines[loop]);
        // the loop's closing line: "}" or "} while (c);" at its head's indentation
        int close = loop + 1;
        while (close < lines.Count && !(Ind(lines[close]) == hi && (lines[close].Trim() == "}" || lines[close].Trim().StartsWith("} while", StringComparison.Ordinal)))) close++;
        if (close >= lines.Count || close < i) continue;
        string? word = null;
        if (!switchBetween && FallsTo(lines, close + 1) == label) word = "break;";
        else
        {
          // the label right before the closing brace: the end of the body
          int p = close - 1;
          while (p > i && lines[p].Trim().Length == 0) p--;
          if (p > i && LabelLine.IsMatch(lines[p]) && LabelLine.Match(lines[p]).Groups[1].Value == label && Ind(lines[p]) == hi + 2) word = "continue;";
        }
        if (word == null) continue;
        lines[i] = t.Substring(0, gp) + word + t.Substring(gp + ("goto " + label + ";").Length);
        changed = true;
      }
      return changed;
    }

    /// <summary>
    /// A loop compiled with its test at the bottom, left as jumps:
    ///   INIT; goto C;  B: BODY  [S: STEP;]  C: if (cond) goto B;
    ///   ->  for (INIT; cond; STEP) { BODY }   (without STEP: while (cond) { BODY })
    /// B must be reached only from the test and C only from the first jump; jumps to S in BODY (outside its own
    /// loops) become continue. INIT moves into the for when it sets the variable STEP changes.
    /// Returns true if anything changed.
    /// </summary>
    private static bool BottomTestedLoops(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      int Refs(string label)
      {
        int n = 0; string g = "goto " + label + ";";
        foreach (var l in lines) if (l.Contains(g)) n++;
        return n;
      }
      bool changed = false;
      for (int i = 0; i + 1 < lines.Count; i++)
      {
        string gt = lines[i].Trim();
        if (!gt.StartsWith("goto L_", StringComparison.Ordinal) || !gt.EndsWith(";", StringComparison.Ordinal)) continue;
        string c = gt.Substring(5, gt.Length - 6);
        int ind = Ind(lines[i]);
        var bm = LabelLine.Match(lines[i + 1]);
        if (!bm.Success || Ind(lines[i + 1]) != ind - 2) continue;
        string b = bm.Groups[1].Value;
        // the test line "C: if (cond) goto B;" further down at the same level
        int cl = -1;
        for (int k = i + 2; k < lines.Count; k++)
        {
          string kt = lines[k];
          if (kt.Trim().Length == 0) continue;
          if (Ind(kt) < ind - 2) break;
          if (Ind(kt) == ind - 2 && LabelLine.IsMatch(kt) && LabelLine.Match(kt).Groups[1].Value == c) { cl = k; break; }
        }
        if (cl < 0 || cl + 1 >= lines.Count) continue;
        var tm = System.Text.RegularExpressions.Regex.Match(lines[cl + 1], @"^(\s*)if \((.*)\) goto " + b + ";$");
        if (!tm.Success || tm.Groups[1].Length != ind) continue;
        if (Refs(b) != 1 || Refs(c) != 1) continue;
        // BODY = i+2 .. cl-1; an optional step label S with one statement right before C
        string? s = null; string? step = null;
        int bodyEnd = cl;
        if (cl - 2 > i + 1 && LabelLine.IsMatch(lines[cl - 2]) && Ind(lines[cl - 2]) == ind - 2)
        {
          string st = lines[cl - 1].Trim();
          if (Ind(lines[cl - 1]) == ind && st.EndsWith(";", StringComparison.Ordinal) && !st.Contains("goto ") &&
              !st.StartsWith("return", StringComparison.Ordinal) && !st.StartsWith("//", StringComparison.Ordinal))
          { s = LabelLine.Match(lines[cl - 2]).Groups[1].Value; step = st.Substring(0, st.Length - 1); bodyEnd = cl - 2; }
        }
        // no other label at the loop's own level inside BODY (a jump into the middle of the loop)
        bool ok = true;
        for (int k = i + 2; k < bodyEnd && ok; k++)
          if (LabelLine.IsMatch(lines[k]) && Ind(lines[k]) <= ind - 2) ok = false;
        if (!ok) continue;
        var body = lines.GetRange(i + 2, bodyEnd - (i + 2));
        // a break or continue in BODY binds to an outer loop (or switch) now and would bind to the new loop
        for (int k = 0; k < body.Count && ok; k++)
        {
          string kt = body[k].Trim();
          bool isBreak = kt == "break;" || kt.EndsWith(" break;", StringComparison.Ordinal);
          bool isCont = kt == "continue;" || kt.EndsWith(" continue;", StringComparison.Ordinal);
          if (!isBreak && !isCont) continue;
          int cur = Ind(body[k]); bool own = false;
          if (IsLoopOrSwitchHead(kt)) own = isBreak || !kt.StartsWith("switch (", StringComparison.Ordinal);
          for (int j = k - 1; j >= 0 && cur > ind && !own; j--)
          {
            string jt = body[j].Trim();
            if (jt.Length == 0) continue;
            int ij = Ind(body[j]);
            if (ij >= cur) continue;
            if (jt == "{") { cur = ij + 1; continue; }
            if (LabelLine.IsMatch(body[j])) continue;
            if (IsLoopOrSwitchHead(jt) && (isBreak || !jt.StartsWith("switch (", StringComparison.Ordinal))) own = true;
            cur = ij;
          }
          if (!own) ok = false;
        }
        if (!ok) continue;
        if (s != null)
        {
          // jumps to S: continue, unless a loop inside BODY would take it; any other jump to S keeps the label
          string gs = "goto " + s + ";";
          int sRefs = Refs(s), conv = 0;
          for (int k = 0; k < body.Count; k++)
          {
            if (!body[k].Contains(gs)) continue;
            int cur = Ind(body[k]); bool inLoop = false;
            for (int j = k - 1; j >= 0 && cur > ind; j--)
            {
              string jt = body[j].Trim();
              if (jt.Length == 0) continue;
              int ij = Ind(body[j]);
              if (ij >= cur) continue;
              if (jt == "{") { cur = ij + 1; continue; }
              if (LabelLine.IsMatch(body[j])) continue;
              if (IsLoopOrSwitchHead(jt) && !jt.StartsWith("switch (", StringComparison.Ordinal)) { inLoop = true; break; }
              cur = ij;
            }
            if (inLoop) continue;
            body[k] = body[k].Replace(gs, "continue;");
            conv++;
          }
          if (conv != sRefs) continue;   // a jump to S from elsewhere: leave it
        }
        string pad = new string(' ', ind);
        string cond = tm.Groups[2].Value;
        // INIT: the assignment right before the first jump, when STEP changes that variable
        string init = "";
        int initAt = -1;
        if (step != null && i > 0)
        {
          var im = System.Text.RegularExpressions.Regex.Match(lines[i - 1].Trim(), @"^(\w+) = [^;]*;$");
          if (im.Success && Ind(lines[i - 1]) == ind && System.Text.RegularExpressions.Regex.IsMatch(step, @"^" + im.Groups[1].Value + @"(\+\+|--| [+-]= .*| = .*)$") &&
              System.Text.RegularExpressions.Regex.IsMatch(cond, @"\b" + im.Groups[1].Value + @"\b"))
          { init = lines[i - 1].Trim().TrimEnd(';'); initAt = i - 1; }
        }
        var outL = new List<string>
        {
          pad + (step != null ? "for (" + init + "; " + cond + "; " + step + ")" : "while (" + cond + ")"),
          pad + "{",
        };
        foreach (var x in body) outL.Add(x.Length == 0 ? "" : "    " + x);
        outL.Add(pad + "}");
        int from = initAt >= 0 ? initAt : i;
        lines.RemoveRange(from, cl + 2 - from);
        lines.InsertRange(from, outL);
        changed = true;
      }
      return changed;
    }

    /// <summary>
    /// Drops unreachable blocks that hold nothing but jumps ("// unreachable" then "goto L;" lines up to the next
    /// label or the end of the block): the compiler's leftovers after a return. Unreachable blocks with other
    /// statements stay, in case the flow analysis missed a way in. Returns true if anything was removed.
    /// </summary>
    private static bool DropDeadJumps(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      bool changed = false;
      for (int i = 0; i < lines.Count; i++)
      {
        if (lines[i].Trim() != "// unreachable") continue;
        int ind = Ind(lines[i]);
        int j = i + 1;
        while (j < lines.Count && lines[j].Trim().StartsWith("goto L_", StringComparison.Ordinal) && Ind(lines[j]) == ind) j++;
        if (j == i + 1) continue;
        bool atEnd = j >= lines.Count || LabelLine.IsMatch(lines[j]) || (lines[j].Trim() == "}" && Ind(lines[j]) < ind) ||
                     lines[j].Trim() == "// unreachable";
        if (!atEnd) continue;
        lines.RemoveRange(i, j - i);
        i--;
        changed = true;
      }
      return changed;
    }

    /// <summary>Removes the label lines no goto refers to; returns true if any was removed.</summary>
    private static bool RemoveUnusedLabels(List<string> lines)
    {
      var used = new HashSet<string>();
      foreach (var l in lines)
        if (l.Contains("goto L_"))
          foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(l, @"goto (L_[0-9A-F]+);")) used.Add(m.Groups[1].Value);
      bool removed = false;
      for (int k = lines.Count - 1; k >= 0; k--)
      {
        if (lines[k].Length == 0 || lines[k][lines[k].Length - 1] != ':') continue;
        var lm = LabelLine.Match(lines[k]);
        if (lm.Success && !used.Contains(lm.Groups[1].Value)) { lines.RemoveAt(k); removed = true; }
      }
      return removed;
    }

    /// <summary>
    /// Whether line <paramref name="k"/> is a break or continue that does not bind inside lines
    /// <paramref name="from"/>..k (no loop, or for a break no loop or switch, encloses it there): moving or wrapping
    /// those lines would change what it leaves.
    /// </summary>
    private static bool LeavesRange(List<string> lines, int from, int k)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      string t = lines[k].Trim();
      bool isBreak = t == "break;" || t.EndsWith(" break;", StringComparison.Ordinal);
      bool isCont = t == "continue;" || t.EndsWith(" continue;", StringComparison.Ordinal);
      if (!isBreak && !isCont) return false;
      bool Owns(string head) => IsLoopOrSwitchHead(head) && (isBreak || !head.StartsWith("switch (", StringComparison.Ordinal));
      if (Owns(t)) return false;   // "while (c) break;"
      int cur = Ind(lines[k]);
      for (int j = k - 1; j >= from; j--)
      {
        string jt = lines[j].Trim();
        if (jt.Length == 0) continue;
        int ij = Ind(lines[j]);
        if (ij >= cur) continue;
        if (jt == "{") { cur = ij + 1; continue; }
        if (LabelLine.IsMatch(lines[j])) continue;
        if (Owns(jt)) return false;
        cur = ij;
      }
      return true;
    }

    private static bool IsLoopOrSwitchHead(string t) =>
      t.StartsWith("while (", StringComparison.Ordinal) || t.StartsWith("for (", StringComparison.Ordinal) ||
      t.StartsWith("foreach (", StringComparison.Ordinal) || t == "do" || t.StartsWith("do ", StringComparison.Ordinal) ||
      t.StartsWith("switch (", StringComparison.Ordinal);

    /// <summary>
    /// Whether line <paramref name="k"/> of an arm body (indented relative to the arm) lies inside a loop or switch of
    /// that body, so that a break there binds to it: an enclosing head is the nearest line above with less indentation
    /// (braces are on lines of their own, at the head's indentation). A loop head with the statement on its own line
    /// ("while (c) break;") counts too.
    /// </summary>
    private static bool InsideLoopOrSwitch(List<string> body, int k)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      if (IsLoopOrSwitchHead(body[k].TrimStart())) return true;
      int cur = Ind(body[k]);
      for (int j = k - 1; j >= 0 && cur > 0; j--)
      {
        string t = body[j].Trim();
        if (t.Length == 0) continue;
        int ij = Ind(body[j]);
        if (ij >= cur) continue;
        if (t == "{") { cur = ij + 1; continue; }   // the head is the next line up, at the brace's indentation
        if (IsLoopOrSwitchHead(t)) return true;
        cur = ij;
      }
      return false;
    }

    /// <summary>Whether line <paramref name="k"/> of an arm body is a break that leaves the switch ("break;" or
    /// "if (c) break;" outside the arm's own loops and switches).</summary>
    private static bool IsSwitchBreak(List<string> body, int k)
    {
      string t = body[k].Trim();
      if (t != "break;" && !(t.StartsWith("if (", StringComparison.Ordinal) && t.EndsWith(") break;", StringComparison.Ordinal))) return false;
      return !InsideLoopOrSwitch(body, k);
    }

    /// <summary>
    /// switch (x) { case a: goto L1; ... default: goto J; }  L1: ...; goto J;  L2: ...;  J: ...
    ///   ->  switch (x) { case a: ...; break; ... default: break; }  J: ...
    /// and   switch (x) { case a: ...; goto J; default: break; }  S;  J: ...  ->  ... default: S; break; }
    /// A block moves into its case when only the switch jumps to its label and it is not entered by fall-through;
    /// a jump to the join J at the end of a case (or fall-through into J) becomes break.
    /// </summary>
    private static bool SwitchJoins(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      bool changed = false;
      for (int i = 0; i < lines.Count; i++)
      {
        string head = lines[i].TrimStart();
        if (!head.StartsWith("switch (", StringComparison.Ordinal)) continue;
        int ind = Ind(lines[i]);
        int close = ParseSwitch(lines, i, out var arms);
        if (close < 0 || arms.Count == 0) continue;
        // an arm ending in a jump to where the switch falls out anyway: break
        {
          string? after = FallsTo(lines, close + 1);
          if (after != null)
          {
            bool any2 = false;
            string gotoAfter = "goto " + after + ";";
            // anywhere in an arm ("if (!c) goto J;" too), unless a loop or switch of the arm would take the break
            foreach (var a in arms)
              for (int k = 0; k < a.Body.Count; k++)
                if (a.Body[k].Contains(gotoAfter) && !InsideLoopOrSwitch(a.Body, k) &&
                    (a.Body[k].Trim() == gotoAfter || a.Body[k].TrimEnd().EndsWith(") " + gotoAfter, StringComparison.Ordinal)))
                { a.Body[k] = a.Body[k].Replace(gotoAfter, "break;"); any2 = true; }
            if (any2)
            {
              var printed = PrintSwitch(head, ind, arms);
              lines.RemoveRange(i, close + 1 - i);
              lines.InsertRange(i, printed);
              changed = true;
              close = i + printed.Count - 1;
            }
          }
        }
        // arms with the same body that ends in a jump share it (case 1: case 4: default: break;)
        for (int a = 0; a < arms.Count; a++)
          for (int b = a + 1; b < arms.Count; b++)
            if (arms[a].Body.Count > 0 && IsTerminator(arms[a].Body[^1].Trim()) && !arms[a].Body[^1].StartsWith(" ", StringComparison.Ordinal) &&
                arms[a].Body.SequenceEqual(arms[b].Body) &&
                // the arm before b must not fall through into it
                arms[b - 1].Body.Count > 0 && IsTerminator(arms[b - 1].Body[^1].Trim()) && !arms[b - 1].Body[^1].StartsWith(" ", StringComparison.Ordinal))
            { arms[a].Labels.AddRange(arms[b].Labels); arms.RemoveAt(b); b--; }
        int ArmGotoCount(string label) => arms.Sum(a => a.Body.Count(b => b.Trim() == "goto " + label + ";"));
        // jumps to the label from outside the switch (the arms may have been merged, so count those apart)
        int RefsOutside(string label)
        {
          int n = 0;
          for (int k = 0; k < lines.Count; k++) if ((k < i || k > close) && lines[k].Contains("goto " + label + ";")) n++;
          return n;
        }
        bool OnlyFromArms(string label) => ArmGotoCount(label) > 0 && RefsOutside(label) == 0;
        // the labeled blocks right after the switch: (label, from, to) with from = label line
        var blocks = new List<(string label, int from, int to)>();
        int p = close + 1;
        while (p < lines.Count && lines[p].Trim().Length == 0) p++;
        string? interlude = null;   // pattern B: statements between the switch and the join
        int interFrom = p;
        while (p < lines.Count)
        {
          var m = LabelLine.Match(lines[p]);
          if (!m.Success) break;
          int li = Ind(lines[p]);
          if (li != ind - 2) break;
          int e = p + 1;
          while (e < lines.Count && !(LabelLine.IsMatch(lines[e]) && Ind(lines[e]) <= li) && !(lines[e].Trim() == "}" && Ind(lines[e]) < ind)) e++;
          blocks.Add((m.Groups[1].Value, p, e));
          p = e;
        }
        bool done = false;
        // pattern A: every arm is a single goto into the blocks
        if (arms.All(a => a.Body.Count == 1 && a.Body[0].StartsWith("goto L_", StringComparison.Ordinal)) && blocks.Count >= 2)
        {
          var targets = arms.Select(a => a.Body[0].Substring(5, a.Body[0].Length - 6)).ToHashSet();
          for (int m = blocks.Count - 1; m >= 1 && !done; m--)
          {
            string join = blocks[m].label;
            bool ok = true;
            var moved = new Dictionary<string, List<string>>();
            for (int b = 0; b < m && ok; b++)
            {
              var (label, from, to) = blocks[b];
              if (!targets.Contains(label) || !OnlyFromArms(label)) { ok = false; break; }
              var body = new List<string>();
              for (int k = from + 1; k < to; k++) body.Add(lines[k].Trim().Length == 0 ? "" : new string(' ', Math.Max(0, Ind(lines[k]) - ind)) + lines[k].TrimStart());
              while (body.Count > 0 && body[^1].Trim().Length == 0) body.RemoveAt(body.Count - 1);
              // a break in the block (of a loop around the switch) would bind to the switch once moved
              if (body.Any(x => x.Trim() == "break;")) { ok = false; break; }
              string last = body.Count > 0 ? body[^1] : "";
              bool hasLoop = body.Any(x => { string t = x.TrimStart(); return t.StartsWith("while (", StringComparison.Ordinal) || t.StartsWith("for (", StringComparison.Ordinal) || t.StartsWith("foreach (", StringComparison.Ordinal) || t == "do" || t.StartsWith("switch (", StringComparison.Ordinal); });
              if (last == "goto " + join + ";") body[^1] = "break;";
              else if (IsTerminator(last.Trim()) && !last.StartsWith(" ", StringComparison.Ordinal)) { }
              else if (b == m - 1) body.Add("break;");                      // falls through into the join
              else { ok = false; break; }                                    // falls into another case block
              if (!hasLoop)
                for (int k = 0; k < body.Count - 1; k++) if (body[k].Trim() == "goto " + join + ";") body[k] = body[k].Replace("goto " + join + ";", "break;");
              moved[label] = body;
            }
            if (!ok) continue;
            // every arm target must now be a moved block or the join
            if (!targets.All(t => moved.ContainsKey(t) || t == join)) continue;
            foreach (var a in arms)
            {
              string t = a.Body[0].Substring(5, a.Body[0].Length - 6);
              a.Body = t == join ? new List<string> { "break;" } : moved[t];
            }
            var outLines = PrintSwitch(head, ind, arms);
            int joinRefsLeft = 0;
            for (int k = 0; k < lines.Count; k++)
            {
              if (k >= i && k < blocks[m].from) continue;
              if (lines[k].Contains("goto " + join + ";")) joinRefsLeft++;
            }
            foreach (var body in moved.Values) joinRefsLeft += body.Count(x => x.Contains("goto " + join + ";"));
            int removeTo = blocks[m].from + (joinRefsLeft == 0 ? 1 : 0);
            lines.RemoveRange(i, removeTo - i);
            lines.InsertRange(i, outLines);
            changed = done = true;
          }
        }
        if (done) continue;
        // pattern B: the switch, then statements S without labels, then J:, and the arms leave by goto J (past S) or
        // by break (into S). Every jump to J becomes break, and S moves to every break that leaves the switch.
        {
          int s = close + 1;
          int e = s;
          while (e < lines.Count && !LabelLine.IsMatch(lines[e]) && !(lines[e].Trim() == "}" && Ind(lines[e]) < ind)) e++;
          if (e >= lines.Count || !LabelLine.IsMatch(lines[e]) || Ind(lines[e]) != ind - 2) continue;
          string join = LabelLine.Match(lines[e]).Groups[1].Value;
          string gotoJ = "goto " + join + ";";
          if (RefsOutside(join) != 0 || !arms.Any(a => a.Body.Any(x => x.Contains(gotoJ)))) continue;
          var inter = lines.GetRange(s, e - s).Where(x => x.Trim().Length > 0).ToList();
          // a break in S belongs to a loop around the switch and would bind to the switch once moved
          if (inter.Any(x => Ind(x) < ind || x.Contains(gotoJ) || x.Trim() == "break;" || x.TrimEnd().EndsWith(" break;", StringComparison.Ordinal) ||
                             x.Trim().StartsWith("case ", StringComparison.Ordinal) || x.Trim().StartsWith("default:", StringComparison.Ordinal))) continue;
          var interRel = inter.Select(x => new string(' ', Ind(x) - ind) + x.TrimStart()).ToList();
          bool ok = true;
          foreach (var a in arms)
          {
            string last = a.Body.Count > 0 ? a.Body[^1] : "";
            // every arm must leave (no fall-through into the next one), so the arms can be reordered and merged
            if (!(IsTerminator(last.Trim()) && !last.StartsWith(" ", StringComparison.Ordinal))) { ok = false; break; }
            // every jump to J must leave the switch once it is a break: not inside a loop or switch of the arm
            for (int k = 0; k < a.Body.Count && ok; k++)
            {
              if (a.Body[k].Contains(gotoJ) && InsideLoopOrSwitch(a.Body, k)) ok = false;
              // a break that leaves into S in a form not rewritten here ("else break;") would skip S
              string t = a.Body[k].Trim();
              if (t.EndsWith("break;", StringComparison.Ordinal) && !IsSwitchBreak(a.Body, k) && !InsideLoopOrSwitch(a.Body, k)) ok = false;
            }
          }
          if (!ok) continue;
          // arms that only break share one arm with S (case 0: case 2: default:); without a default arm, a value
          // no case names falls out of the switch into S as well, so the shared arm gets the default label
          var plainBreak = arms.Where(a => a.Body.Count == 1 && a.Body[0] == "break;").ToList();
          bool hasDefault = arms.Any(a => a.Labels.Contains("default:"));
          int sites = (plainBreak.Count > 0 || (!hasDefault && interRel.Count > 0)) ? 1 : 0;
          foreach (var a in arms)
            if (!plainBreak.Contains(a))
              for (int k = 0; k < a.Body.Count; k++)
                if (IsSwitchBreak(a.Body, k)) sites++;
          // S is copied to every place that leaves into it: once, or a few times when it is short
          if (interRel.Count > 0 && !(sites <= 1 && interRel.Count <= 40) && !(sites <= 4 && interRel.Count <= 2)) continue;
          var newArms = new List<SwitchArm>();
          SwitchArm? shared = null;
          foreach (var a in arms)
          {
            if (plainBreak.Contains(a))
            {
              if (shared == null) { shared = new SwitchArm(); newArms.Add(shared); }
              shared.Labels.AddRange(a.Labels);
              continue;
            }
            var body = new List<string>();
            for (int k = 0; k < a.Body.Count; k++)
            {
              string b = a.Body[k];
              int bi = b.Length - b.TrimStart().Length;
              string pad = new string(' ', bi);
              if (IsSwitchBreak(a.Body, k) && interRel.Count > 0)
              {
                string t = b.Trim();
                if (t == "break;")
                {
                  body.AddRange(interRel.Select(x => pad + x));
                  body.Add(b);
                }
                else
                {
                  // "if (c) break;"  ->  if (c) { S; break; }
                  body.Add(pad + t.Substring(0, t.Length - " break;".Length));
                  body.Add(pad + "{");
                  body.AddRange(interRel.Select(x => pad + "    " + x));
                  body.Add(pad + "    break;");
                  body.Add(pad + "}");
                }
                continue;
              }
              body.Add(b.Contains(gotoJ) ? b.Replace(gotoJ, "break;") : b);
            }
            a.Body = body;
            newArms.Add(a);
          }
          if (shared != null || (!hasDefault && interRel.Count > 0))
          {
            if (shared == null) { shared = new SwitchArm(); newArms.Add(shared); }
            if (!hasDefault && interRel.Count > 0) shared.Labels.Add("default:");
            shared.Body.AddRange(interRel);
            shared.Body.Add("break;");
            // the shared arm last, so that "default:" closes the list of its labels
            newArms.Remove(shared); newArms.Add(shared);
          }
          var outLines = PrintSwitch(head, ind, newArms);
          lines.RemoveRange(i, e + 1 - i);   // switch, S and the join label
          lines.InsertRange(i, outLines);
          changed = true;
        }
      }
      return changed;
    }

    /// <summary>
    /// while (c) { ...; goto L; ... L: step; }  ->  for (; c; step) { ...; continue; ... }  when every jump to L comes
    /// from the loop body outside nested loops.
    /// </summary>
    private static void ForLoops(List<string> lines)
    {
      static int Ind(string l) => l.Length - l.TrimStart().Length;
      for (int i = 0; i + 1 < lines.Count; i++)
      {
        string head = lines[i].TrimStart();
        if (!head.StartsWith("while (", StringComparison.Ordinal) || !head.EndsWith(")", StringComparison.Ordinal) || lines[i + 1].Trim() != "{") continue;
        int ind = Ind(lines[i]);
        int j = i + 2;
        while (j < lines.Count && !(lines[j].Trim() == "}" && Ind(lines[j]) == ind)) j++;
        if (j >= lines.Count || j - 2 <= i + 1) continue;
        string step = lines[j - 1].Trim();
        var lab = System.Text.RegularExpressions.Regex.Match(lines[j - 2].Trim(), @"^(L_[0-9A-F]+):$");
        if (!lab.Success || Ind(lines[j - 1]) != ind + 4 || !step.EndsWith(";", StringComparison.Ordinal) || step.StartsWith("return", StringComparison.Ordinal) ||
            step.Contains("goto") || step.StartsWith("L_", StringComparison.Ordinal)) continue;
        string label = lab.Groups[1].Value;
        // the label must be referenced only inside this loop
        int total = 0, inside = 0;
        for (int k = 0; k < lines.Count; k++)
          if (lines[k].Contains("goto " + label + ";")) { total++; if (k > i && k < j) inside++; }
        if (total == 0 || total != inside) continue;
        // not from nested loops
        bool nested = false;
        for (int k = i + 2; k < j - 2 && !nested; k++)
        {
          string t = lines[k].TrimStart();
          if (!(t.StartsWith("while (", StringComparison.Ordinal) || t == "do" || t.StartsWith("for (", StringComparison.Ordinal))) continue;
          int ki = Ind(lines[k]);
          int e = k + 1;
          while (e < j && !(lines[e].Trim().StartsWith("}", StringComparison.Ordinal) && Ind(lines[e]) == ki)) e++;
          for (int q = k; q <= e && q < j; q++) if (lines[q].Contains("goto " + label + ";")) { nested = true; break; }
          k = e;
        }
        if (nested) continue;
        string cond = head.Substring(7, head.Length - 8);
        lines[i] = new string(' ', ind) + "for (; " + cond + "; " + step.TrimEnd(';') + ")";
        for (int k = i + 2; k < j - 2; k++) lines[k] = lines[k].Replace("goto " + label + ";", "continue;");
        lines.RemoveRange(j - 2, 2);
      }
      // while (c) { ...; v++; } with no continue  ->  for (; c; v++)
      for (int i = 0; i + 1 < lines.Count; i++)
      {
        string head = lines[i].TrimStart();
        if (!head.StartsWith("while (", StringComparison.Ordinal) || !head.EndsWith(")", StringComparison.Ordinal) || lines[i + 1].Trim() != "{") continue;
        int ind = Ind(lines[i]);
        int j = i + 2;
        while (j < lines.Count && !(lines[j].Trim() == "}" && Ind(lines[j]) == ind)) j++;
        if (j >= lines.Count || j - 1 <= i + 2) continue;
        var st = System.Text.RegularExpressions.Regex.Match(lines[j - 1].Trim(), @"^(\w+)(\+\+|--| \+= \d+| -= \d+);$");
        if (!st.Success || Ind(lines[j - 1]) != ind + 4) continue;
        string cond = head.Substring(7, head.Length - 8);
        if (!System.Text.RegularExpressions.Regex.IsMatch(cond, @"\b" + st.Groups[1].Value + @"\b")) continue;
        bool hasContinue = false;
        for (int k = i + 2; k < j - 1; k++) if (lines[k].Contains("continue;") || System.Text.RegularExpressions.Regex.IsMatch(lines[k], @"^\s*L_[0-9A-F]+:$")) { hasContinue = true; break; }
        if (hasContinue) continue;   // conservative: a continue (even of a nested loop) or a label keeps the while
        lines[i] = new string(' ', ind) + "for (; " + cond + "; " + lines[j - 1].Trim().TrimEnd(';') + ")";
        lines.RemoveAt(j - 1);
      }
      // v = e; for (; c; s)  ->  for (v = e; c; s)  when v is the loop variable
      for (int i = 1; i < lines.Count; i++)
      {
        var f = System.Text.RegularExpressions.Regex.Match(lines[i], @"^(\s*)for \(; (.*); (.*)\)$");
        if (!f.Success) continue;
        var a = System.Text.RegularExpressions.Regex.Match(lines[i - 1], @"^(\s*)(\w+) = ([^;]+);$");
        if (!a.Success || a.Groups[1].Value != f.Groups[1].Value) continue;
        string v = a.Groups[2].Value;
        if (!System.Text.RegularExpressions.Regex.IsMatch(f.Groups[3].Value, @"^" + v + @"\b")) continue;
        lines[i] = f.Groups[1].Value + "for (" + v + " = " + a.Groups[3].Value + "; " + f.Groups[2].Value + "; " + f.Groups[3].Value + ")";
        lines.RemoveAt(i - 1); i--;
      }
      // for (i = 0; i < c.count; i++) { x = c[i]; ... }  ->  foreach (x in c) { ... }   (i used nowhere else)
      for (int i = 0; i + 2 < lines.Count; i++)
      {
        var f = System.Text.RegularExpressions.Regex.Match(lines[i], @"^(\s*)for \((\w+) = 0; \2 < ([\w.\->\[\]]+)\.count; \2\+\+\)$");
        if (!f.Success || lines[i + 1].Trim() != "{") continue;
        string ix = f.Groups[2].Value, coll = f.Groups[3].Value;
        var first = System.Text.RegularExpressions.Regex.Match(lines[i + 2].Trim(), @"^(\w+) = " + System.Text.RegularExpressions.Regex.Escape(coll) + @"\[" + ix + @"\];$");
        if (!first.Success) continue;
        int ind = Ind(lines[i]);
        int j = i + 3;
        while (j < lines.Count && !(lines[j].Trim() == "}" && Ind(lines[j]) == ind)) j++;
        if (j >= lines.Count) continue;
        bool used = false;
        for (int k = i + 3; k < j && !used; k++) used = System.Text.RegularExpressions.Regex.IsMatch(lines[k], @"\b" + ix + @"\b");
        // the index must not be read after the loop either
        for (int k = j + 1; k < lines.Count && !used; k++)
        {
          if (System.Text.RegularExpressions.Regex.IsMatch(lines[k], @"^\s*(for \()?" + ix + @" = ")) break;
          used = System.Text.RegularExpressions.Regex.IsMatch(lines[k], @"\b" + ix + @"\b");
        }
        if (used) continue;
        lines[i] = f.Groups[1].Value + "foreach (" + first.Groups[1].Value + " in " + coll + ")";
        lines.RemoveAt(i + 2);
      }
    }

    /// <summary>
    /// memset(&amp;X, 0, n); X.a = x; X.b = y; use(X[k])  ->  use({ .a = x, .b = y })  when X is not read again before
    /// the next memset of X (a struct value built in a reused variable).
    /// </summary>
    private static void FoldMemsetLiterals(List<string> lines)
    {
      var ms = new System.Text.RegularExpressions.Regex(@"^(\s*)memset\(&(local\d+), 0, (0x[0-9A-F]+|\d+)\);$");
      for (int i = 0; i < lines.Count; i++)
      {
        var d = ms.Match(lines[i]);
        if (!d.Success) continue;
        string ind = d.Groups[1].Value, v = d.Groups[2].Value;
        var fm = new System.Text.RegularExpressions.Regex(@"^" + System.Text.RegularExpressions.Regex.Escape(ind) + v + @"\.(\w+) = (.+);$");
        var fields = new List<string>();
        int k = i + 1;
        while (k < lines.Count)
        {
          var m = fm.Match(lines[k]);
          if (!m.Success || System.Text.RegularExpressions.Regex.IsMatch(m.Groups[2].Value, @"\b" + v + @"\b")) break;
          fields.Add("." + m.Groups[1].Value + " = " + m.Groups[2].Value);
          k++;
        }
        if (fields.Count == 0 || k >= lines.Count || !lines[k].StartsWith(ind, StringComparison.Ordinal)) continue;
        // the use: one whole-value read X or X[n] in this statement
        var uses = System.Text.RegularExpressions.Regex.Matches(lines[k], @"&?\b" + v + @"\b(\[\d+\])?(?![.\w\[])");
        int all = System.Text.RegularExpressions.Regex.Matches(lines[k], @"\b" + v + @"\b").Count;
        if (uses.Count != 1 || all != 1 || uses[0].Value.StartsWith("&", StringComparison.Ordinal)) continue;
        // not read again before it is cleared again (or never)
        bool ok = true;
        for (int j = k + 1; j < lines.Count; j++)
        {
          if (!System.Text.RegularExpressions.Regex.IsMatch(lines[j], @"\b" + v + @"\b")) continue;
          var m2 = ms.Match(lines[j]);
          ok = m2.Success && m2.Groups[2].Value == v && m2.Groups[1].Value == ind;
          break;
        }
        if (!ok) continue;
        string lit = "{ " + string.Join(", ", fields) + " }";
        lines[k] = lines[k].Substring(0, uses[0].Index) + lit + lines[k].Substring(uses[0].Index + uses[0].Length);
        lines.RemoveRange(i, k - i);
        i--;
      }
    }

    /// <summary>tmpN = {}; tmpN.a = x; tmpN.b = y; ... use(tmpN)  ->  use({ .a = x, .b = y })  (tmpN used once more).</summary>
    private static void FoldStructLiterals(List<string> lines)
    {
      FoldMemsetLiterals(lines);
      var def = new System.Text.RegularExpressions.Regex(@"^(\s*)(tmp\d+) = \{\};(  // \d+ slots?)?$");
      for (int i = 0; i < lines.Count; i++)
      {
        var d = def.Match(lines[i]);
        if (!d.Success) continue;
        string v = d.Groups[2].Value, ind = d.Groups[1].Value;
        var fields = new List<string>();
        int k = i + 1;
        var fm = new System.Text.RegularExpressions.Regex(@"^" + System.Text.RegularExpressions.Regex.Escape(ind) + v + @"\.(\w+) = (.+);$");
        while (k < lines.Count)
        {
          var m = fm.Match(lines[k]);
          if (!m.Success || System.Text.RegularExpressions.Regex.IsMatch(m.Groups[2].Value, @"\b" + v + @"\b")) break;
          fields.Add("." + m.Groups[1].Value + " = " + m.Groups[2].Value);
          k++;
        }
        if (fields.Count == 0 || k >= lines.Count) continue;
        // constant-only literals may move over statements that do not touch tmpN (same block)
        int firstAfter = k;
        if (fields.All(f => ConstText.IsMatch(f.Substring(f.IndexOf(" = ", StringComparison.Ordinal) + 3))))
          while (k < lines.Count && lines[k].StartsWith(ind, StringComparison.Ordinal) && !System.Text.RegularExpressions.Regex.IsMatch(lines[k], @"\b" + v + @"\b") &&
                 lines[k].Trim() != "{" && lines[k].Trim() != "}" && !lines[k].TrimStart().StartsWith("L_", StringComparison.Ordinal) &&
                 !(lines[k].Length > ind.Length && lines[k][ind.Length] == ' '))
            k++;
        if (k >= lines.Count) continue;
        // exactly one further use, in that statement
        string rest = string.Join("\n", lines.Skip(k + 1));
        if (System.Text.RegularExpressions.Regex.IsMatch(rest, @"\b" + v + @"\b")) continue;
        if (System.Text.RegularExpressions.Regex.Matches(lines[k], @"&?\b" + v + @"\b").Count != 1 || lines[k].Contains("&" + v)) continue;
        string lit = "{ " + string.Join(", ", fields) + " }";
        lines[k] = System.Text.RegularExpressions.Regex.Replace(lines[k], @"\b" + v + @"\b", lit.Replace("$", "$$"));
        lines.RemoveRange(i, firstAfter - i);
        i--;
      }
    }

    // ── boolean materialisation (C# compiles bool expressions to branches) ──

    private static readonly System.Text.RegularExpressions.Regex AssignConst =
      new System.Text.RegularExpressions.Regex(@"^(\w+(?:\.\w+|->\w+)*) = ([01]);$");
    private static readonly System.Text.RegularExpressions.Regex ReturnConst = new System.Text.RegularExpressions.Regex(@"^return ([01]);$");

    /// <summary>True when a condition is already 0/1 valued (comparison, negation, logic).</summary>
    private static bool IsBoolText(string c)
    {
      if (c.StartsWith("!", StringComparison.Ordinal) && !c.StartsWith("!=", StringComparison.Ordinal)) return true;
      int depth = 0;
      for (int i = 0; i < c.Length; i++)
      {
        char ch = c[i];
        if (ch == '(' || ch == '[') depth++;
        else if (ch == ')' || ch == ']') depth--;
        else if (depth == 0 && i + 1 < c.Length)
        {
          string two = c.Substring(i, 2);
          if (two is "==" or "!=" or "<=" or ">=" or "&&" or "||") return true;
          if ((ch == '<' || ch == '>') && c[i + 1] == ' ' && i > 0 && c[i - 1] == ' ') return true;
        }
      }
      return false;
    }

    private static string NotText(string c)
    {
      if (c.StartsWith("!", StringComparison.Ordinal) && !c.StartsWith("!=", StringComparison.Ordinal))
      {
        string inner = c.Substring(1);
        if (inner.StartsWith("(", StringComparison.Ordinal) && inner.EndsWith(")", StringComparison.Ordinal)) inner = inner.Substring(1, inner.Length - 2);
        return inner;
      }
      return c.All(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '.' || ch == '>' || ch == '-') ? "!" + c : "!(" + c + ")";
    }

    /// <summary>Value of a condition as 0/1: the condition itself when boolean, else "(c) != 0".</summary>
    private static string BoolValue(string c) => IsBoolText(c) || System.Text.RegularExpressions.Regex.IsMatch(c, @"^s\d+$") ? c : IsPrimaryText(c) ? c + " != 0" : "(" + c + ") != 0";

    /// <summary>A primary expression (name, member access, call, index): no spaces outside brackets.</summary>
    private static bool IsPrimaryText(string c)
    {
      int depth = 0;
      foreach (char ch in c)
      {
        if (ch == '(' || ch == '[') depth++;
        else if (ch == ')' || ch == ']') depth--;
        else if (depth == 0 && ch == ' ') return false;
      }
      return depth == 0 && c.Length > 0;
    }

    /// <summary>
    /// if (c) { x = 1; } else { x = 0; }  ->  x = c;      if (c) { return 1; } return 0;  ->  return c;
    /// </summary>
    private static void Simplify(List<Node> seq)
    {
      for (int i = 0; i < seq.Count; i++)
      {
        switch (seq[i])
        {
          case IfN f:
            Simplify(f.Then); if (f.Else != null) Simplify(f.Else);
            if (f.Else != null && f.Then.Count == 1 && f.Else.Count == 1 && f.Then[0] is StmtN a && f.Else[0] is StmtN b)
            {
              var ma = AssignConst.Match(a.T); var mb = AssignConst.Match(b.T);
              if (ma.Success && mb.Success && ma.Groups[1].Value == mb.Groups[1].Value && ma.Groups[2].Value != mb.Groups[2].Value)
              {
                string cond = ma.Groups[2].Value == "1" ? BoolValue(f.Cond) : BoolValue(NotText(f.Cond));
                seq[i] = new StmtN(ma.Groups[1].Value + " = " + cond + ";");
                continue;
              }
            }
            if (f.Else == null && f.Then.Count == 1 && f.Then[0] is RetN r1 && i + 1 < seq.Count && seq[i + 1] is RetN r2)
            {
              var m1 = ReturnConst.Match(r1.T); var m2 = ReturnConst.Match(r2.T);
              if (m1.Success && m2.Success && m1.Groups[1].Value != m2.Groups[1].Value)
              {
                string cond = m1.Groups[1].Value == "1" ? BoolValue(f.Cond) : BoolValue(NotText(f.Cond));
                seq[i] = new RetN("return " + cond + ";");
                seq.RemoveAt(i + 1);
              }
            }
            break;
          case LoopN l: Simplify(l.Body); break;
          case SwitchBlockN s: foreach (var c in s.Cases) Simplify(c.body); break;
        }
      }
    }

    /// <summary>
    /// Argument names: "this" for instance methods, declared parameter names where the type table has them and the
    /// list fits the argument count (one slot per parameter); null = keep argN.
    /// </summary>
    private string?[] ArgNames(out string?[] types)
    {
      var names = new string?[_f.Args];
      types = new string?[_f.Args];
      var m = _f.Method;
      if (m == null || _f.Types == null) return names;
      int first = m.Instance ? 1 : 0;
      if (m.Instance && _f.Args > 0) names[0] = "this";
      if (m.Params == null || first + m.Params.Count != _f.Args) return names;
      var used = new HashSet<string>(StringComparer.Ordinal) { "this" };
      for (int k = 0; k < m.Params.Count; k++)
      {
        types[first + k] = _f.Types.TypeName(m.Params[k].Type);
        string? n = _f.Types.ParamName(m.Params[k].Name);
        if (n != null && System.Text.RegularExpressions.Regex.IsMatch(n, @"^[A-Za-z_]\w*$") && used.Add(n)) names[first + k] = n;
      }
      return names;
    }

    // ── translation ─────────────────────────────────────────────────────

    private void Emit(string s) => _out.Add(new StmtN(s));
    private void Push(Expr e) { for (int p = 0; p < e.W; p++) _stack.Add(new Slot(e, p)); }

    private List<Slot> PopSlots(int n)
    {
      // A multi-slot value with side effects (a call returning several slots) whose parts are taken apart would be
      // printed once per part (f()[0], f()[1], ...): it goes into a temp first (t = f(); ... t[0] ... t[1]).
      if (n > 0 && n < _stack.Count + 1)
      {
        int from = Math.Max(0, _stack.Count - n);
        for (int i = from; i < _stack.Count; i++)
        {
          var e = _stack[i].E;
          if (e.W <= 1 || !e.Side) continue;
          int inTop = 0, all = 0;
          for (int k = 0; k < _stack.Count; k++) if (ReferenceEquals(_stack[k].E, e)) { all++; if (k >= from) inTop++; }
          if (inTop < all) DupSafe(_stack[i]);
        }
      }
      var r = new List<Slot>(n);
      for (int i = 0; i < n; i++)
      {
        if (_stack.Count == 0)
        {
          r.Add(new Slot(new Expr("?"), 0));
          if (UnderflowProbe != null) UnderflowProbe(DescribeUnderflow());
          continue;
        }
        r.Add(_stack[^1]);
        _stack.RemoveAt(_stack.Count - 1);
      }
      r.Reverse();
      return r;
    }

    private static Expr Combine(List<Slot> slots)
    {
      if (slots.Count == 0) return new Expr("{}");
      if (slots.Count == slots[0].E.W && slots[0].Part == 0 && slots.All(s => ReferenceEquals(s.E, slots[0].E)) &&
          slots.Select((s, i) => s.Part == i).All(b => b))
        return slots[0].E;
      if (slots.Count == 1) return new Expr(slots[0].Text, slots[0].E.W == 1 ? slots[0].E.P : Expr.Postfix);
      // consecutive single-slot variables (s2, s3 / local4, local5, ...) form one value: s2 / local4[2]
      if (slots.All(s => s.E.W == 1) && Consecutive(slots, out string prefix, out int first))
        return new Expr(prefix == "s" ? "s" + first : prefix + first + "[" + slots.Count + "]", Expr.Postfix, slots.Count);
      return new Expr("{" + string.Join(", ", Args(slots)) + "}", Expr.Prim, slots.Count);
    }

    private static bool Consecutive(List<Slot> slots, out string prefix, out int first)
    {
      prefix = ""; first = -1;
      for (int i = 0; i < slots.Count; i++)
      {
        string t = slots[i].E.T;
        int d = t.Length;
        while (d > 0 && char.IsDigit(t[d - 1])) d--;
        if (d == 0 || d == t.Length || !(t.Substring(0, d) is "s" or "local" or "arg")) return false;
        int n = int.Parse(t.Substring(d), CultureInfo.InvariantCulture);
        if (i == 0) { prefix = t.Substring(0, d); first = n; }
        else if (t.Substring(0, d) != prefix || n != first + i) return false;
      }
      return true;
    }

    private Expr Pop(int w = 1) => Combine(PopSlots(w));

    /// <summary>Groups slots into argument texts (an intact multi-slot value is one argument).</summary>
    private static List<string> Args(List<Slot> slots)
    {
      var r = new List<string>();
      for (int i = 0; i < slots.Count;)
      {
        var e = slots[i].E;
        if (e.W > 1 && slots[i].Part == 0 && i + e.W <= slots.Count &&
            Enumerable.Range(0, e.W).All(k => ReferenceEquals(slots[i + k].E, e) && slots[i + k].Part == k))
        {
          r.Add(e.T); i += e.W; continue;
        }
        r.Add(slots[i].Text); i++;
      }
      return r;
    }

    private static string Field(int size, int off, bool signed = false)
    {
      string p = size switch { 1 => signed ? "sb" : "b", 2 => signed ? "sw" : "w", 4 => "d", 8 => "q", 16 => "v", _ => "m" };
      return p + "_" + off.ToString("X", CultureInfo.InvariantCulture);
    }

    private static string Access(Expr ptr, int off, int size, bool signed = false)
    {
      string f = Field(size, off, signed);
      // &x->f / &x.y -> x.f / x.y.f
      if (ptr.P == Expr.Unary && ptr.T.StartsWith("&", StringComparison.Ordinal) && !ptr.T.StartsWith("&&", StringComparison.Ordinal))
      {
        string inner = ptr.T.Substring(1);
        if (IsIdent(inner) || IsPostfixChain(inner)) return inner + "." + f;
      }
      return Expr.Wrap(ptr, Expr.Postfix) + "->" + f;
    }

    private static bool IsIdent(string s) => s.Length > 0 && s.All(c => char.IsLetterOrDigit(c) || c == '_');

    /// <summary>a->b.c[d] style chains without top-level operators (safe to append ".field").</summary>
    private static bool IsPostfixChain(string s)
    {
      int depth = 0;
      for (int i = 0; i < s.Length; i++)
      {
        char c = s[i];
        if (c == '(' || c == '[') depth++;
        else if (c == ')' || c == ']') depth--;
        else if (depth == 0 && !(char.IsLetterOrDigit(c) || c == '_' || c == '.' || (c == '-' && i + 1 < s.Length && s[i + 1] == '>') || (c == '>' && i > 0 && s[i - 1] == '-')))
          return false;
      }
      return depth == 0 && s.Length > 0 && (char.IsLetter(s[0]) || s[0] == '_');
    }

    private static string Hex(long v) => v < 10 && v > -10 ? v.ToString(CultureInfo.InvariantCulture) : (v < 0 ? "-0x" + (-v).ToString("X", CultureInfo.InvariantCulture) : "0x" + v.ToString("X", CultureInfo.InvariantCulture));

    /// <summary>
    /// 64-bit constants are mostly composite keys: high half = hash of a group/namespace, low half = hash of the
    /// name (thousands of keys share ~150 high halves). Show them split so the group is visible.
    /// </summary>
    private static string U64Literal(ulong v)
    {
      uint hi = (uint)(v >> 32), lo = (uint)v;
      if (hi == 0) return Hex((long)v);
      if (hi == 0xFFFFFFFF && lo >= 0x80000000) return Hex((long)v);
      // scripts are .NET-like: 64-bit constants are also doubles (0x3FECCCCCCCCCCCCD = 0.9)
      int exp = (int)((v >> 52) & 0x7FF);
      if (exp >= 0x3C0 && exp <= 0x440)
      {
        string r = BitConverter.Int64BitsToDouble((long)v).ToString("R", CultureInfo.InvariantCulture);
        if (!r.Contains('E') && r.TrimStart('-').Replace(".", "").Trim('0').Length <= 8) return r.Contains('.') ? r : r + ".0";
      }
      string loText = lo == 0 ? "0" : ScriptTypesVI.HashString(lo) is string ls ? "\"" + ls + "\"" : "0x" + lo.ToString("X8", CultureInfo.InvariantCulture);
      if (KeyGroups.TryGetValue(hi, out var g)) return "key(\"" + g + "\", " + loText + ")";
      if (lo == 0) return "0x" + v.ToString("X", CultureInfo.InvariantCulture);
      return "key(0x" + hi.ToString("X8", CultureInfo.InvariantCulture) + ", " + loText + ")";
    }

    /// <summary>
    /// Names of key groups (high half = joaat of the lowercase group name). The verified ones are animation track
    /// types (as in RAGE clips: bone/mover/facial/generic/camera × translation/rotation/scale/control) plus the
    /// gameplay blackboard; the low half is the id inside the group (bone id, control name hash, entry hash).
    /// Only names whose hash occurs in the scripts are ever shown, so plausible extra track names are harmless.
    /// </summary>
    private static readonly Dictionary<uint, string> KeyGroups = BuildKeyGroups();

    private static Dictionary<uint, string> BuildKeyGroups()
    {
      var d = new Dictionary<uint, string>();
      foreach (var dom in new[] { "bone", "mover", "moverabsolute", "moverdelta", "facial", "generic", "camera", "metaped" })
        foreach (var kind in new[] { "translation", "rotation", "scale", "control", "constraint", "limit", "tinting" })
          d[ScriptTypesVI.Joaat(dom + kind)] = dom + kind;
      foreach (var n in new[] { "gameplayblackboard", "visibility", "color", "particledata", "shaderframeindex", "shaderslideu", "shaderslidev",
                                "shaderrotateuv", "lightintensity", "lightfalloff", "lightconeangle", "lightdirection",
                                "camerafieldofview", "cameradepthoffield", "camerafocallength", "camerafocusdistance" })
        d[ScriptTypesVI.Joaat(n)] = n;
      return d;
    }

    /// <summary><c>key(G, 0) | (ulong)x</c> → <c>key(G, x)</c> (key built at runtime from a group and an id).</summary>
    private static string? CombineKey(Expr a, string op, Expr b)
    {
      if (op != "|") return null;
      if (!a.T.StartsWith("key(", StringComparison.Ordinal) || !a.T.EndsWith(", 0)", StringComparison.Ordinal)) { (a, b) = (b, a); }
      if (!a.T.StartsWith("key(", StringComparison.Ordinal) || !a.T.EndsWith(", 0)", StringComparison.Ordinal)) return null;
      string id = b.P >= Expr.Unary && b.T.StartsWith("(ulong)", StringComparison.Ordinal) ? b.T.Substring(7) : b.T;
      return a.T.Substring(0, a.T.Length - 4) + ", " + id + ")";
    }

    private static string U32Literal(uint v)
    {
      if (v >= 0x10000 && ScriptTypesVI.HashString(v) is string hs) return "joaat(\"" + hs + "\")";
      int exp = (int)((v >> 23) & 0xFF);
      if (v != 0 && exp >= 0x60 && exp <= 0xA0)
      {
        float f = BitConverter.Int32BitsToSingle((int)v);
        string r = f.ToString("R", CultureInfo.InvariantCulture);
        string digits = r.TrimStart('-').Replace(".", "").TrimStart('0');
        // up to 5 significant digits: about 1 in 1,300 hashes looks like such a float (6 digits: 1 in 400)
        if (!r.Contains('E') && digits.Length <= 5) return r.Contains('.') ? r + "f" : r + ".0f";
      }
      if (v < 0x10000) return v.ToString(CultureInfo.InvariantCulture);
      return "0x" + v.ToString("X8", CultureInfo.InvariantCulture);
    }

    private static string FloatLiteral(uint v)
    {
      float f = BitConverter.Int32BitsToSingle((int)v);
      string r = f.ToString("R", CultureInfo.InvariantCulture);
      return r.Contains('.') || r.Contains('E') || r.Contains('N') || r.Contains('I') ? r + "f" : r + ".0f";
    }

    private Expr Var(bool arg, int index) => new Expr((arg ? "arg" : "local") + index.ToString(CultureInfo.InvariantCulture));

    private Expr DupSafe(Slot s)
    {
      if (!s.E.Side) return s.E;
      string t = "t" + (_temps++).ToString(CultureInfo.InvariantCulture);
      Emit(t + " = " + s.E.T + ";");
      var e = new Expr(t, Expr.Prim, s.E.W);
      for (int i = 0; i < _stack.Count; i++)
        if (ReferenceEquals(_stack[i].E, s.E)) _stack[i] = new Slot(e, _stack[i].Part);
      return e;
    }

    private static string Negate(Expr c)
    {
      if (c.CmpOp != null)
      {
        string inv = c.CmpOp switch { "==" => "!=", "!=" => "==", "<" => ">=", ">=" => "<", ">" => "<=", "<=" => ">", _ => "" };
        if (inv.Length > 0) return c.CmpL + " " + inv + " " + c.CmpR;
      }
      if (c.P == Expr.Unary && c.T.StartsWith("!", StringComparison.Ordinal) && !c.T.StartsWith("!=", StringComparison.Ordinal))
      {
        string inner = c.T.Substring(1);
        return inner.StartsWith("(", StringComparison.Ordinal) && inner.EndsWith(")", StringComparison.Ordinal) ? inner.Substring(1, inner.Length - 2) : inner;
      }
      return "!" + Expr.Wrap(c, Expr.Unary);
    }

    private static Expr Cmp(Expr a, string op, Expr b)
    {
      int p = op == "==" || op == "!=" ? Expr.Eq : Expr.Rel;
      string l = Expr.Wrap(a, p + 1), r = Expr.Wrap(b, p + 1);
      return new Expr(l + " " + op + " " + r, p) { CmpOp = op, CmpL = l, CmpR = r, Side = a.Side || b.Side };
    }

    /// <summary>
    /// Moves the live stack into s0..sN (values crossing a block boundary). An intact
    /// multi-slot value goes into one temp: s2 = vec covers s2 and s3.
    /// </summary>
    private readonly Dictionary<int, List<int>> _layouts = new Dictionary<int, List<int>>();

    /// <summary>Remembers how the spilled temps group into values, for the blocks entered next.</summary>
    private void Spill(params int[] targets)
    {
      Spill();
      var layout = new List<int>();
      for (int i = 0; i < _stack.Count;) { layout.Add(_stack[i].E.W); i += Math.Max(1, _stack[i].E.W); }
      foreach (int t in targets) if (!_layouts.ContainsKey(t)) _layouts[t] = layout;
    }

    private void Spill()
    {
      for (int i = 0; i < _stack.Count;)
      {
        var e = _stack[i].E;
        int w = 1;
        if (e.W > 1 && _stack[i].Part == 0 && i + e.W <= _stack.Count &&
            Enumerable.Range(0, e.W).All(k => ReferenceEquals(_stack[i + k].E, e) && _stack[i + k].Part == k))
          w = e.W;
        string name = "s" + i.ToString(CultureInfo.InvariantCulture);
        string text = w > 1 ? e.T : _stack[i].Text;
        if (text != name) Emit(name + " = " + text + ";");
        var t = new Expr(name, Expr.Prim, w);
        for (int k = 0; k < w; k++) _stack[i + k] = new Slot(t, k);
        i += w;
      }
    }

    private void Ref(int target) => _refs[target] = (_refs.TryGetValue(target, out int n) ? n : 0) + 1;

    /// <summary>For tools/DecompilerCheck: told about every slot taken from an empty stack (a "?" in the text).</summary>
    internal static Action<string>? UnderflowProbe;
    private int _curIndex;
    private bool _curUnreachable;

    /// <summary>
    /// What an underflow happened at: the instruction, whether its block was found unreachable, and the nearest
    /// instruction before it whose stack effect was inferred (the likely cause).
    /// </summary>
    private string DescribeUnderflow()
    {
      var list = _d.List;
      var ins = list[_curIndex];
      string cause = "none";
      for (int k = _curIndex - 1; k >= _f.First; k--)
      {
        if (_d.Effect(list[k], out _, out _, out string? key)) continue;
        string kk = key!;
        // group keys of one kind: method ids and offsets differ per call
        if (kk.StartsWith("vret:", StringComparison.Ordinal)) kk = "vret:*:" + kk.Substring(kk.LastIndexOf(':') + 1);
        else if (kk.StartsWith("387@", StringComparison.Ordinal)) kk = "387@*";
        else if (kk.StartsWith("call:", StringComparison.Ordinal)) kk = "call:*";
        else if (kk.StartsWith("iret:", StringComparison.Ordinal)) kk = "iret:*";
        else if (kk.Contains(':')) kk = kk.Substring(0, kk.IndexOf(':')) + ":" + (kk.EndsWith(":*", StringComparison.Ordinal) ? "*" : "operands");
        cause = kk + (_d.Solved(key!) != 0 || _d.IsSolved(key!) ? "" : " (unsolved)");
        break;
      }
      return "at " + ins.Opcode.ToString(CultureInfo.InvariantCulture) + " " + OpcodesVI.Spec[ins.Opcode].Kind +
             (_curUnreachable ? " | unreachable block" : "") + " | inferred before: " + cause;
    }

    private void Translate()
    {
      var list = _d.List;
      // block leaders and entry depths
      var leaders = new HashSet<int> { _f.First };
      for (int i = _f.First; i < _f.End; i++)
      {
        var k = OpcodesVI.Spec[list[i].Opcode].Kind;
        if (k == OpKindVI.Jump || k == OpKindVI.JumpIf || k == OpKindVI.JumpCmp || k == OpKindVI.Return || k == OpKindVI.Switch)
        {
          foreach (int s in _d.Successors(_f, i)) leaders.Add(s);
          if (i + 1 < _f.End) leaders.Add(i + 1);
        }
      }
      var depth = new Dictionary<int, int> { [_f.First] = 0 };
      var work = new Stack<int>();
      work.Push(_f.First);
      while (work.Count > 0)
      {
        int i = work.Pop();
        _d.ResolvedEffect(list[i], out int pop, out int push);
        int after = Math.Max(0, depth[i] - pop + push);
        foreach (int n in _d.Successors(_f, i))
          if (!depth.ContainsKey(n)) { depth[n] = after; work.Push(n); }
      }

      bool fallsIn = false;
      for (int i = _f.First; i < _f.End; i++)
      {
        var ins = list[i];
        _curIndex = i;
        if (leaders.Contains(i) && i != _f.First)
        {
          if (fallsIn) Spill(ins.Offset);
          _out.Add(new LabelN(ins.Offset));
          _stack = new List<Slot>();
          _curUnreachable = !depth.ContainsKey(i);
          if (depth.TryGetValue(i, out int dd))
          {
            var layout = _layouts.TryGetValue(ins.Offset, out var l) && l.Sum() == dd ? l : Enumerable.Repeat(1, dd).ToList();
            int at = 0;
            foreach (int w in layout)
            {
              var t = new Expr("s" + at.ToString(CultureInfo.InvariantCulture), Expr.Prim, w);
              for (int k = 0; k < w; k++) _stack.Add(new Slot(t, k));
              at += w;
            }
          }
          else
            Emit("// unreachable");
        }
        fallsIn = TranslateOne(ins);
      }
    }

    /// <summary>Translates one instruction; returns false when control does not fall through.</summary>
    private bool TranslateOne(InstructionVI ins)
    {
      var s = OpcodesVI.Spec[ins.Opcode];
      int w = s.Size == 16 ? 2 : 1;
      switch (s.Kind)
      {
        case OpKindVI.Nop: case OpKindVI.Enter:
          if (ins.Opcode == 249 || ins.Opcode == 143 || ins.Opcode == 373)   // in-place: S-n = *S-n / S-n + 8 / box(S-n)
          {
            int n = Op.U8(ins, 0);
            if (n >= 1 && n <= _stack.Count)
            {
              var sl = _stack[_stack.Count - n];
              var e = sl.E.W == 1 ? sl.E : new Expr(sl.Text, Expr.Postfix);
              var r = ins.Opcode == 249 ? Deref(e, 1)
                    : ins.Opcode == 143 ? new Expr(Expr.Wrap(e, Expr.Add) + " + 8", Expr.Add, 1, e.Side)
                    : new Expr("box(" + e.T + ")", Expr.Prim, 1, true);
              _stack[_stack.Count - n] = new Slot(r, 0);
            }
          }
          return true;

        case OpKindVI.PushArg: case OpKindVI.PushLocal:
        {
          int idx = s.Index >= 0 ? (int)s.Index : Op.W(ins, 0, s.Wide);
          var v = Var(s.Kind == OpKindVI.PushArg, idx);
          v.W = w;
          Push(v);
          return true;
        }
        case OpKindVI.PushArgs: case OpKindVI.PushLocals:
        {
          int start = Op.W(ins, 0, s.Wide), n = s.Wide == 2 ? Op.U16(ins, 2) : Op.U8(ins, 1);
          for (int k = 0; k < n; k++) Push(Var(s.Kind == OpKindVI.PushArgs, start + k));
          return true;
        }
        case OpKindVI.StoreArg: case OpKindVI.StoreLocal:
        {
          int idx = s.Index >= 0 ? (int)s.Index : Op.W(ins, 0, s.Wide);
          var val = Pop(w);
          Emit(Var(s.Kind == OpKindVI.StoreArg, idx).T + " = " + val.T + ";");
          return true;
        }
        case OpKindVI.StoreArgs: case OpKindVI.StoreLocals:
        {
          int start = Op.W(ins, 0, s.Wide), n = s.Wide == 2 ? Op.U16(ins, 2) : Op.U8(ins, 1);
          var val = Pop(n);
          Emit(Var(s.Kind == OpKindVI.StoreArgs, start).T + (n > 1 ? "[" + n + "]" : "") + " = " + val.T + ";");
          return true;
        }
        case OpKindVI.ArgAddr: case OpKindVI.LocalAddr:
          Push(new Expr("&" + Var(s.Kind == OpKindVI.ArgAddr, Op.W(ins, 0, s.Wide)).T, Expr.Unary));
          return true;
        case OpKindVI.StoreLocalKeep:
        {
          var name = Var(false, Op.U8(ins, 0));
          var val = Pop(w);
          Emit(name.T + " = " + val.T + ";");
          name.W = w;
          Push(name);
          return true;
        }
        case OpKindVI.PushConst:
          PushConst(ins, s);
          return true;
        case OpKindVI.Dup:
        {
          var top = PopSlots(1)[0];
          var e = DupSafe(top);
          _stack.Add(new Slot(e, top.Part)); _stack.Add(new Slot(e, top.Part));
          return true;
        }
        case OpKindVI.DupN:
        {
          int n = Op.U8(ins, 0);
          var top = PopSlots(n);
          var copy = top.Select(x => new Slot(DupSafe(x), x.Part)).ToList();
          _stack.AddRange(copy); _stack.AddRange(copy);
          return true;
        }
        case OpKindVI.Pick:
        {
          int n = Op.U8(ins, 0);
          if (n >= 1 && n <= _stack.Count) { var sl = _stack[_stack.Count - n]; _stack.Add(new Slot(DupSafe(sl), sl.Part)); }
          else Push(new Expr("stack[-" + n + "]"));
          return true;
        }
        case OpKindVI.Drop: case OpKindVI.DropN:
        {
          int n = s.Kind == OpKindVI.Drop ? 1 : Op.U8(ins, 0);
          foreach (var sl in PopSlots(n))
            if (sl.E.Side && sl.Part == 0) Emit(sl.E.T + ";");
          return true;
        }
        case OpKindVI.LoadField:
        {
          var p = Pop();
          int off = Op.W(ins, 0, s.Wide) + s.Base;
          Push(new Expr(Access(p, off, s.Size, s.Signed), Expr.Postfix, w, p.Side));
          return true;
        }
        case OpKindVI.ThisField:
          Push(new Expr(Access(new Expr("arg0"), Op.U8(ins, 0) + s.Base, s.Size), Expr.Postfix));
          return true;
        case OpKindVI.LoadFieldN:
        {
          var p = Pop();
          int off = Op.W(ins, 0, s.Wide) + s.Base;
          int size = s.Wide == 2 ? Op.U16(ins, 2) : Op.U8(ins, 1);
          Push(new Expr(Access(p, off, 0), Expr.Postfix, Op.Slots(size), p.Side));
          return true;
        }
        case OpKindVI.FieldAddr:
        {
          var p = Pop();
          int off = Op.W(ins, 0, s.Wide) + s.Base;
          Push(new Expr("&" + Access(p, off, 0), Expr.Unary, 1, p.Side));
          return true;
        }
        case OpKindVI.StoreField:
        {
          var v = Pop(w);
          var p = Pop();
          Emit(Access(p, Op.W(ins, 0, s.Wide) + s.Base, s.Size) + " = " + v.T + ";");
          return true;
        }
        case OpKindVI.StoreFieldN:
        {
          int size = s.Wide == 2 ? Op.U16(ins, 2) : Op.U8(ins, 1);
          var v = Pop(Op.Slots(size));
          var p = Pop();
          Emit(Access(p, Op.W(ins, 0, s.Wide) + s.Base, 0) + " = " + v.T + ";  // " + Hex(size) + " bytes");
          return true;
        }
        case OpKindVI.StoreFieldSlots:
        {
          int n = Op.U8(ins, 1);
          var v = Pop(n);
          var p = Pop();
          Emit(Access(p, Op.U8(ins, 0) + s.Base, 0) + " = " + v.T + ";  // " + n + (s.Size == 4 ? " x 32-bit" : " x 64-bit"));
          return true;
        }
        case OpKindVI.StackExtract: case OpKindVI.StackExtractN:
        {
          int n = Op.U8(ins, 0);
          var v = Pop(n);
          int off = Op.U8(ins, 1);
          int size = s.Kind == OpKindVI.StackExtractN ? Op.U8(ins, 2) : s.Size;
          string f = Field(s.Kind == OpKindVI.StackExtractN ? 0 : size, off, s.Signed);
          Push(new Expr(Expr.Wrap(v, Expr.Postfix) + "." + f, Expr.Postfix, s.Kind == OpKindVI.StackExtractN ? Op.Slots(size) : w, v.Side));
          return true;
        }
        case OpKindVI.Deref:
        {
          var p = Pop();
          Push(Deref(p, 1));
          return true;
        }
        case OpKindVI.DerefN:
        {
          var p = Pop();
          Push(Deref(p, Op.Slots(Op.U16(ins, 0))));
          return true;
        }
        case OpKindVI.StorePtr:
        {
          var v = Pop();
          var p = Pop();
          Emit(Deref(p, 1).T + " = " + v.T + ";");
          return true;
        }
        case OpKindVI.Binary:
        {
          int vw = s.Type == 'v' ? 2 : 1;
          var b = Pop(vw); var a = Pop(vw);
          int p = s.Sym switch { "*" or "/" or "%" => Expr.Mul, "+" or "-" => Expr.Add, "<<" or ">>" => Expr.Shift, "&" => Expr.BAnd, "^" => Expr.BXor, "|" => Expr.BOr, _ => Expr.Add };
          if (vw == 1 && CombineKey(a, s.Sym, b) is string key) { Push(new Expr(key, Expr.Prim, 1, a.Side || b.Side)); return true; }
          Push(new Expr(Expr.Wrap(a, p) + " " + s.Sym + " " + Expr.Wrap(b, p + 1), p, vw, a.Side || b.Side));
          return true;
        }
        case OpKindVI.Unary:
        {
          var a = Pop();
          bool add = s.Sym.StartsWith("{0} ", StringComparison.Ordinal);
          int p = add ? Expr.Add : Expr.Unary;
          Push(new Expr(string.Format(CultureInfo.InvariantCulture, s.Sym, Expr.Wrap(a, add ? Expr.Add : Expr.Unary)), p, 1, a.Side));
          return true;
        }
        case OpKindVI.Compare:
        {
          if (s.Pop == 1) { var a = Pop(); Push(Cmp(a, "!=", new Expr("0"))); return true; }
          var b2 = Pop(); var a2 = Pop();
          Push(Cmp(a2, s.Sym, b2));
          return true;
        }
        case OpKindVI.Func:
        {
          var args = PopSlots(s.Pop);
          string call = s.Sym + "(" + string.Join(", ", Args(args)) + ")";
          bool side = s.Sym.StartsWith("op_", StringComparison.Ordinal) || args.Any(a => a.E.Side);
          if (s.Push == 0) Emit(call + ";");
          else Push(new Expr(call, Expr.Prim, s.Push, side));
          return true;
        }
        case OpKindVI.Select:
        {
          var b = Pop(); var a = Pop(); var c = Pop();
          Push(new Expr(Expr.Wrap(c, Expr.Cond + 1) + " ? " + Expr.Wrap(b, Expr.Cond + 1) + " : " + Expr.Wrap(a, Expr.Cond), Expr.Cond, 1, a.Side || b.Side || c.Side));
          return true;
        }
        case OpKindVI.SelectImm:
        {
          var c = Pop();
          string v0, v1;
          if (s.Size == 1) { v0 = Hex(Op.U8(ins, 0)); v1 = Hex(Op.U8(ins, 1)); }
          else if (s.Size == 4) { v0 = U32Literal(Op.U32(ins, 0)); v1 = U32Literal(Op.U32(ins, 4)); }
          else { v0 = U64Literal(Op.U64(ins, 0)); v1 = U64Literal(Op.U64(ins, 8)); }
          Push(new Expr(Expr.Wrap(c, Expr.Cond + 1) + " ? " + v1 + " : " + v0, Expr.Cond, 1, c.Side));
          return true;
        }
        case OpKindVI.Jump:
        {
          int t = ScriptDecompilerVI.JumpTarget(ins);
          Spill(t);
          _out.Add(new GotoN(t)); Ref(t);
          return false;
        }
        case OpKindVI.JumpIf:
        {
          var c = Pop();
          int t = ScriptDecompilerVI.JumpTarget(ins);
          string jump = s.WhenZero ? Negate(c) : c.T;
          string fall = s.WhenZero ? c.T : Negate(c);
          Spill(t, ins.Offset + ins.Length);
          _out.Add(new CondN(jump, fall, t)); Ref(t);
          return true;
        }
        case OpKindVI.JumpCmp:
        {
          var b = Pop(); var a = Pop();
          var c = Cmp(a, s.Sym, b);
          int t = ScriptDecompilerVI.JumpTarget(ins);
          Spill(t, ins.Offset + ins.Length);
          _out.Add(new CondN(c.T, Negate(c), t)); Ref(t);
          return true;
        }
        case OpKindVI.Switch:
        {
          var v = Pop();
          var cases = _d.Cases(ins.Offset);
          Spill(cases.Select(x => x.target).Append(ins.Offset + ins.Length).ToArray());
          foreach (var c in cases) Ref(c.target);
          int def = ins.Offset + ins.Length;
          _out.Add(new SwitchN(v.T, cases, def)); Ref(def);
          return true;
        }
        case OpKindVI.Call:
        {
          int target = s.Wide == 4 ? Op.S32(ins, 1) : Op.U16(ins, 1);
          var f = Op.U8(ins, 0) == 0 ? _d.FuncAt(target) : null;
          _d.ResolvedEffect(ins, out int pop, out int push);
          var args = PopSlots(pop);
          var lib = Op.U8(ins, 0) != 0 ? _d.Link.Import(Op.U8(ins, 0)) : null;
          string name = f != null ? f.Name
            : lib != null && lib.FunctionAt.TryGetValue(target, out var lf) ? lib.Name + "." + lf.Name
            : (lib != null ? lib.Name : "prog" + Op.U8(ins, 0)) + "." + "func_" + Hex(target);
          string call = name + "(" + string.Join(", ", Args(args)) + ")";
          if (push == 0) Emit(call + ";"); else Push(new Expr(call, Expr.Prim, push, true));
          return true;
        }
        case OpKindVI.VCall:
        {
          int nargs = Op.U8(ins, 0);
          uint method = s.Wide == 4 ? Op.U32(ins, 1) : (uint)Op.W(ins, 1, s.Wide);
          int code = Op.U8(ins, 1 + s.Wide);
          _d.ResolvedEffect(ins, out _, out int push);
          var args = Args(PopSlots(nargs));
          string obj = args.Count > 0 ? args[0] : "?";
          // operand = interface type id + method slot in that interface (resolved per object type at runtime)
          var sig = _d.Types.Method(method, code);
          string mname = sig != null ? _d.Types.MethodDisplay(sig) : "m" + code.ToString("X2", CultureInfo.InvariantCulture);
          string call = (IsIdent(obj) ? obj : "(" + obj + ")") + "->" + TypeName(method) + "::" + mname +
                        "(" + string.Join(", ", args.Skip(1)) + ")";
          if (push == 0) Emit(call + ";");
          else Push(new Expr(call, Expr.Prim, push, true));
          return true;
        }
        case OpKindVI.Native:
        {
          uint rva = Op.U32(ins, 0);
          int argc = Op.U8(ins, 4), retc = Op.U8(ins, 5);
          var args = PopSlots(argc);
          string call = _d.NativeName(rva) + "(" + string.Join(", ", Args(args)) + ")";
          if (retc == 0) Emit(call + ";"); else Push(new Expr(call, Expr.Prim, retc, true));
          return true;
        }
        case OpKindVI.CallIndirect:
        {
          // pops the target (first slot) and the arguments, pushes the results
          int argc = Op.U16(ins, 0), retc = Op.U16(ins, 2);
          var args = PopSlots(argc);
          var parts = Args(args).ToList();
          string call = parts.Count == 0 ? "call_indirect()" : "(" + parts[0] + ")(" + string.Join(", ", parts.Skip(1)) + ")";
          if (retc == 0) Emit(call + ";"); else Push(new Expr(call, Expr.Postfix, retc, true));
          return true;
        }
        case OpKindVI.Return:
        {
          int n = ins.Opcode == 146 ? Op.U8(ins, 0) : (int)s.Index;
          if (n == 0) _out.Add(new RetN("return;"));
          else _out.Add(new RetN("return " + Pop(n).T + ";"));
          return false;
        }
        case OpKindVI.IncVar:
        {
          var v = Var(s.IsArg, Op.U8(ins, 0));
          string op = s.Delta > 0 ? "++" : "--";
          if (s.Post) Push(new Expr(v.T + op, Expr.Postfix, 1, true));
          else Emit(v.T + op + ";");
          return true;
        }
        case OpKindVI.IncField:
        {
          var p = Pop();
          Emit(Access(p, Op.U8(ins, 0) + s.Base, 4) + (s.Delta > 0 ? "++;" : "--;"));
          return true;
        }
        case OpKindVI.ArrayCount:
        {
          var a = Pop();
          Push(new Expr(Expr.Wrap(a, Expr.Postfix) + ".count", Expr.Postfix, 1, a.Side));
          return true;
        }
        case OpKindVI.ArrayLoad: case OpKindVI.ArrayAddr: case OpKindVI.ArrayLoadN:
        {
          int push = 1;
          if (s.Kind == OpKindVI.ArrayLoadN) { _d.ResolvedEffect(ins, out _, out push); push = Math.Max(1, push); }
          var i = Pop(); var a = Pop();
          string t = Expr.Wrap(a, Expr.Postfix) + "[" + i.T + "]";
          Push(s.Kind == OpKindVI.ArrayAddr ? new Expr("&" + t, Expr.Unary, 1, a.Side || i.Side) : new Expr(t, Expr.Postfix, push, a.Side || i.Side));
          return true;
        }
        case OpKindVI.ArrayStore: case OpKindVI.ArrayStoreN:
        {
          var v = Pop(s.Kind == OpKindVI.ArrayStoreN ? Op.U8(ins, 0) : 1);
          var i = Pop(); var a = Pop();
          Emit(Expr.Wrap(a, Expr.Postfix) + "[" + i.T + "] = " + v.T + ";");
          return true;
        }
        case OpKindVI.StaticLoad: case OpKindVI.StaticLoadN: case OpKindVI.StaticAddr: case OpKindVI.StaticStore: case OpKindVI.StaticStoreN:
        {
          // short forms: u8 program, u8 byte offset (N: then u8 size); long forms: u8 program, u32 offset (N: u16 size)
          int prog = Op.U8(ins, 0);
          uint off = s.Wide == 2 ? (uint)Op.U8(ins, 1) : Op.U32(ins, 1);
          string pn = prog == 0 ? "" : (_d.Link.Import(prog)?.Name ?? "prog" + prog) + ".";
          string g = pn + "static_" + off.ToString("X", CultureInfo.InvariantCulture);
          _d.ResolvedEffect(ins, out int pop, out int push);
          if (s.Kind == OpKindVI.StaticAddr) Push(new Expr("&" + g, Expr.Unary));
          else if (s.Kind == OpKindVI.StaticLoad || s.Kind == OpKindVI.StaticLoadN) Push(new Expr(g, Expr.Prim, Math.Max(1, push)));
          else Emit(g + " = " + Pop(Math.Max(1, pop)).T + ";");
          return true;
        }
        case OpKindVI.GlobalLoad: case OpKindVI.GlobalLoadN: case OpKindVI.GlobalAddr: case OpKindVI.GlobalStoreN:
        {
          string g = "global" + Op.U8(ins, 0) + "_" + Op.U32(ins, 1).ToString("X", CultureInfo.InvariantCulture);
          if (s.Kind == OpKindVI.GlobalAddr) Push(new Expr("&" + g, Expr.Unary));
          else if (s.Kind == OpKindVI.GlobalLoad) Push(new Expr(g, Expr.Prim, w));
          else if (s.Kind == OpKindVI.GlobalLoadN) Push(new Expr(g, Expr.Prim, Op.Slots(Op.U16(ins, 5))));
          else Emit(g + " = " + Pop(Op.Slots(Op.U16(ins, 5))).T + ";");
          return true;
        }
        case OpKindVI.AllocTemp:
        {
          int n = s.Wide == 2 ? Op.U16(ins, 0) : Op.U8(ins, 0);
          int k = Math.Max(0, (s.Wide == 2 ? Op.U8(ins, 2) : Op.U8(ins, 1)) - 1);
          var keep = PopSlots(k);
          string name = "tmp" + (_temps++).ToString(CultureInfo.InvariantCulture);
          Emit(name + " = {};  // " + n + " slots");
          Push(new Expr(name, Expr.Prim, n));
          Push(new Expr("&" + name, Expr.Unary));
          _stack.AddRange(keep);
          return true;
        }
        case OpKindVI.Alloca:
          Push(new Expr("alloca(" + Pop().T + ")", Expr.Prim, 1, true));
          return true;
        case OpKindVI.IndexPtr:
        {
          var i = Pop(); var p = Pop();
          Push(new Expr("index(" + p.T + ", " + i.T + ", " + Op.U8(ins, 0) + ")", Expr.Prim, 1, p.Side || i.Side));
          return true;
        }
        case OpKindVI.StackAddr:
          Push(new Expr("&stack[-" + Op.U8(ins, 0) + "]", Expr.Unary));
          return true;
        case OpKindVI.MemZero:
          Emit("memset(" + Pop().T + ", 0, " + Hex(Op.U16(ins, 0)) + ");");
          return true;
        case OpKindVI.MemEq:
        {
          var b = Pop(); var a = Pop();
          Push(new Expr("memcmp(" + a.T + ", " + b.T + ", " + Hex(Op.U16(ins, 0)) + ") == 0", Expr.Eq, 1, a.Side || b.Side));
          return true;
        }
        case OpKindVI.FuncRef:
        {
          int prog = Op.U8(ins, 0), off = Op.S32(ins, 1);
          var f = prog == 0 ? _d.FuncAt(off) : null;
          Push(new Expr("&" + (f != null ? f.Name : "prog" + prog + "_" + Hex(off)), Expr.Unary));
          return true;
        }
        case OpKindVI.VFuncRef:
        {
          var obj = Pop();
          uint iface = Op.U32(ins, 0);
          int slot = s.Wide == 2 ? Op.U16(ins, 4) : Op.U8(ins, 4);
          var sig = _d.Types.Method(iface, slot);
          string mname = sig != null ? _d.Types.MethodDisplay(sig) : "m" + slot.ToString("X2", CultureInfo.InvariantCulture);
          Push(new Expr("&" + Expr.Wrap(obj, Expr.Postfix) + "->" + TypeName(iface) + "::" + mname, Expr.Unary, 1, obj.Side));
          return true;
        }
        case OpKindVI.NewObject:
        {
          int k = Math.Max(0, Op.U8(ins, 4) - 1);
          var keep = PopSlots(k);
          string name = "obj" + (_temps++).ToString(CultureInfo.InvariantCulture);
          Emit(name + " = new " + TypeName(Op.U32(ins, 0)) + ";");
          var e = new Expr(name);
          Push(e); Push(e);
          _stack.AddRange(keep);
          return true;
        }
        case OpKindVI.StoreTyped:
        {
          _d.ResolvedEffect(ins, out int pop, out _);
          var v = Pop(Math.Max(1, pop - 1));
          var p = pop >= 2 ? Pop() : new Expr("?");
          Emit("*" + Expr.Wrap(p, Expr.Unary) + " = " + v.T + ";  // " + TypeName(Op.U32(ins, 0)));
          return true;
        }
        case OpKindVI.TypeOp:
        {
          var args = Args(PopSlots(s.Pop));
          string call = s.Sym + "<" + TypeName(Op.U32(ins, 0)) + ">(" + string.Join(", ", args) + ")";
          if (s.Push == 0) Emit(call + ";"); else Push(new Expr(call, Expr.Prim, s.Push, true));
          return true;
        }
        default: // Interop, Unknown
        {
          _d.ResolvedEffect(ins, out int pop, out int push);
          var args = Args(PopSlots(pop));
          string name = s.Sym.Length > 0 ? s.Sym : OpcodesVI.Name(ins.Opcode).ToLowerInvariant();
          if ((s.Kind == OpKindVI.Interop || s.Kind == OpKindVI.InteropNew) && EngineApiVI.Methods.TryGetValue(Op.U16(ins, 0), out var api))
          {
            string mn = _d.Types.MethodName(api.Hash) ?? "m_" + api.Hash.ToString("X8", CultureInfo.InvariantCulture);
            string owner = TypeName(0x80000000u | (uint)(Op.U16(ins, 0) >> 8));
            string call2 = (s.Kind == OpKindVI.InteropNew ? "new " : "") + owner + (s.Kind == OpKindVI.InteropNew ? "" : "." + mn) + "(" + string.Join(", ", args) + ")";
            // Type.GetTypeFromHandle(typeof(X)) is how C# compiles typeof(X)
            if (owner == "Type" && mn == "GetTypeFromHandle" && args.Count == 1 && args[0].StartsWith("typeof(", StringComparison.Ordinal))
            { Push(new Expr(args[0], Expr.Prim, push)); return true; }
            if (push == 0) Emit(call2 + ";"); else Push(new Expr(call2, Expr.Prim, push, true));
            return true;
          }
          string imm = ins.Operands.Length > 0 ? "<" + string.Join(", ", ImmText(ins)) + ">" : "";
          string call = name + imm + "(" + string.Join(", ", args) + ")";
          if (push == 0) Emit(call + ";"); else Push(new Expr(call, Expr.Prim, push, true));
          return true;
        }
      }
    }

    /// <summary>*p, with *&x simplified to x.</summary>
    private static Expr Deref(Expr p, int w)
    {
      if (p.P == Expr.Unary && p.T.StartsWith("&", StringComparison.Ordinal) && !p.T.StartsWith("&&", StringComparison.Ordinal))
      {
        string inner = p.T.Substring(1);
        if (IsIdent(inner) || IsPostfixChain(inner)) return new Expr(inner, Expr.Postfix, w, p.Side);
      }
      return new Expr("*" + Expr.Wrap(p, Expr.Unary), Expr.Unary, w, p.Side);
    }

    private string TypeName(uint id) => _d.Types.TypeName(id);

    private static IEnumerable<string> ImmText(InstructionVI ins)
    {
      string fmt = OpcodesVI.Operands[ins.Opcode];
      int at = 0;
      for (int k = 0; k + 1 < fmt.Length && at < ins.Operands.Length; k += 2)
      {
        int size = fmt[k + 1] - '0';
        if (at + size > ins.Operands.Length) break;
        long v = size == 1 ? ins.Operands[at] : size == 2 ? Op.U16(ins, at) : Op.U32(ins, at);
        yield return Hex(v);
        at += size;
      }
    }

    private void PushConst(InstructionVI ins, OpSpecVI s)
    {
      switch (s.Sym)
      {
        case "imm": Push(new Expr(s.Index.ToString(CultureInfo.InvariantCulture), s.Index < 0 ? Expr.Unary : Expr.Prim)); break;
        case "f1": Push(new Expr("1.0f")); break;
        case "u8": Push(new Expr(Hex(Op.U8(ins, 0)))); break;
        case "u32": Push(new Expr(U32Literal(Op.U32(ins, 0)))); break;
        case "f32":
        {
          // PUSH_F32 also loads type handles (ldtoken): a denormal bit pattern is a type id, not a float
          uint v = Op.U32(ins, 0);
          if ((v & 0x7F800000) == 0 && (v & 0x007FFFFF) != 0) Push(new Expr("typeof(" + TypeName(v) + ")"));
          else Push(new Expr(FloatLiteral(v)));
          break;
        }
        case "u64": Push(new Expr(U64Literal(Op.U64(ins, 0)))); break;
        case "bit": Push(new Expr("(1 << " + Op.U8(ins, 0) + ")", Expr.Prim)); break;
        case "u8x4": for (int i = 0; i < 4; i++) Push(new Expr(Hex(Op.U8(ins, i)))); break;
        case "u32x4": for (int i = 0; i < 4; i++) Push(new Expr(U32Literal(Op.U32(ins, i * 4)))); break;
        case "vec3":
          Push(new Expr("vec3(" + FloatLiteral(Op.U32(ins, 0)) + ", " + FloatLiteral(Op.U32(ins, 4)) + ", " + FloatLiteral(Op.U32(ins, 8)) + ")", Expr.Prim, 2));
          break;
        default: Push(new Expr("?")); break;
      }
    }

    // ── structuring ─────────────────────────────────────────────────────

    private int Refs(int label) => _refs.TryGetValue(label, out int n) ? n : 0;
    private void Unref(int label) { if (_refs.TryGetValue(label, out int n)) _refs[label] = n - 1; }

    /// <summary>Counts, per label, the references made from inside <paramref name="nodes"/> (deep).</summary>
    private static void CountRefs(IEnumerable<Node> nodes, Dictionary<int, int> into, HashSet<int>? defined)
    {
      foreach (var n in nodes)
      {
        switch (n)
        {
          case LabelN l: defined?.Add(l.Off); break;
          case GotoN g: into[g.Target] = (into.TryGetValue(g.Target, out int a) ? a : 0) + 1; break;
          case CondN c: into[c.Target] = (into.TryGetValue(c.Target, out int b) ? b : 0) + 1; break;
          case SwitchN s:
            foreach (var cs in s.Cases) into[cs.target] = (into.TryGetValue(cs.target, out int x) ? x : 0) + 1;
            into[s.Default] = (into.TryGetValue(s.Default, out int y) ? y : 0) + 1;
            break;
          case IfN i: CountRefs(i.Then, into, defined); if (i.Else != null) CountRefs(i.Else, into, defined); break;
          case LoopN lp: CountRefs(lp.Body, into, defined); break;
          case SwitchBlockN sb: foreach (var c in sb.Cases) CountRefs(c.body, into, defined); break;
        }
      }
    }

    /// <summary>True when every label defined in seq[a..b] is referenced only from inside seq[a..b].</summary>
    private bool SingleEntry(List<Node> seq, int a, int b)
    {
      if (a > b) return true;
      var inside = new Dictionary<int, int>();
      var defined = new HashSet<int>();
      CountRefs(seq.GetRange(a, b - a + 1), inside, defined);
      foreach (int l in defined)
        if (Refs(l) > (inside.TryGetValue(l, out int n) ? n : 0)) return false;
      return true;
    }

    private void Structure(List<Node> seq, ref int budget)
    {
      bool changed = true;
      while (changed && budget-- > 0)
      {
        changed = false;
        // goto to the very next label
        for (int i = 0; i + 1 < seq.Count; i++)
          if (seq[i] is GotoN g && NextLabel(seq, i + 1, g.Target)) { Unref(g.Target); seq.RemoveAt(i); changed = true; break; }
        if (changed) continue;
        // drop unreferenced labels
        for (int i = 0; i < seq.Count; i++)
          if (seq[i] is LabelN l && Refs(l.Off) <= 0) { seq.RemoveAt(i); changed = true; break; }
        if (changed) continue;
        // positions of labels and of the last top-level jump to each label
        var labelPos = new Dictionary<int, int>();
        var lastRef = new Dictionary<int, int>();
        for (int i = 0; i < seq.Count; i++)
        {
          if (seq[i] is LabelN lb) labelPos[lb.Off] = i;
          else if (seq[i] is GotoN gg) lastRef[gg.Target] = i;
          else if (seq[i] is CondN cc) lastRef[cc.Target] = i;
        }
        // rotated loops: goto C; B: body; C: if (cond) goto B;   ->   while (cond) { body }
        for (int i = 0; i + 1 < seq.Count && !changed; i++)
        {
          if (!(seq[i] is GotoN g0) || !(seq[i + 1] is LabelN bl)) continue;
          if (!labelPos.TryGetValue(g0.Target, out int c) || c <= i + 1 || c + 1 >= seq.Count) continue;
          if (!(seq[c + 1] is CondN back) || back.Target != bl.Off || Refs(bl.Off) != 1) continue;
          if (!SingleEntry(seq, i + 2, c - 1)) continue;
          // a break / continue of an outer loop in the body would bind to this one
          if (HasJumpOut(seq.GetRange(i + 2, Math.Max(0, c - i - 2)))) continue;
          var inside = new Dictionary<int, int>();
          CountRefs(seq.GetRange(i + 2, Math.Max(0, c - i - 2)), inside, null);
          if ((inside.TryGetValue(g0.Target, out int ci) ? ci : 0) + 1 != Refs(g0.Target)) continue;
          int exitOff = c + 2 < seq.Count && seq[c + 2] is LabelN ex ? ex.Off : -1;
          var body = seq.GetRange(i + 2, c - i - 2);
          Unref(bl.Off); Unref(g0.Target);
          seq.RemoveRange(i, c + 2 - i);
          seq.Insert(i, new LoopN(back.Jump, false, body));
          ReplaceJumps(body, g0.Target, exitOff);
          Structure(body, ref budget);
          changed = true;
        }
        if (changed) continue;
        // loops: label T ... goto T (back edge)
        for (int i = 0; i < seq.Count && !changed; i++)
        {
          if (!(seq[i] is LabelN top)) continue;
          if (!lastRef.TryGetValue(top.Off, out int k) || k <= i) continue;
          // all references to T must come from inside the loop
          var inside = new Dictionary<int, int>();
          CountRefs(seq.GetRange(i + 1, k - i), inside, null);
          if ((inside.TryGetValue(top.Off, out int ti) ? ti : 0) < Refs(top.Off)) continue;
          if (!SingleEntry(seq, i + 1, k)) continue;
          if (HasJumpOut(seq.GetRange(i + 1, k - i))) continue;
          int exitOff = k + 1 < seq.Count && seq[k + 1] is LabelN ex ? ex.Off : -1;
          List<Node> body;
          LoopN loop;
          if (seq[k] is CondN back)
          {
            body = seq.GetRange(i + 1, k - i - 1);
            loop = new LoopN(back.Jump, true, body);
            Unref(top.Off);
          }
          else if (i + 1 < k && seq[i + 1] is CondN head && head.Target == exitOff)
          {
            body = seq.GetRange(i + 2, k - i - 2);
            loop = new LoopN(head.Fall, false, body);
            Unref(head.Target); Unref(top.Off);
          }
          else
          {
            body = seq.GetRange(i + 1, k - i - 1);
            loop = new LoopN(null, false, body);
            Unref(top.Off);
          }
          seq.RemoveRange(i + 1, k - i);
          seq.Insert(i + 1, loop);
          // in a do-while, "continue" would test the condition: a jump back to the top stays a goto
          ReplaceJumps(body, loop.DoWhile ? -1 : top.Off, exitOff);
          Structure(body, ref budget);
          changed = true;
        }
        if (changed) continue;
        // switch with case bodies laid out after it
        for (int i = 0; i < seq.Count && !changed; i++)
          if (seq[i] is SwitchN sw && TryStructureSwitch(seq, i, sw, labelPos, ref budget)) changed = true;
        if (changed) continue;
        // if / if-else on forward conditional jumps
        for (int i = 0; i < seq.Count && !changed; i++)
        {
          if (!(seq[i] is CondN c)) continue;
          if (!labelPos.TryGetValue(c.Target, out int j) || j <= i || !SingleEntry(seq, i + 1, j - 1)) continue;
          var then = seq.GetRange(i + 1, j - i - 1);
          List<Node>? els = null;
          int end = j;
          if (then.Count > 0 && then[^1] is GotoN tail && Refs(c.Target) == 1)
          {
            int m = labelPos.TryGetValue(tail.Target, out int mm) ? mm : -1;
            if (m > j && SingleEntry(seq, j + 1, m - 1))
            {
              els = seq.GetRange(j + 1, m - j - 1);
              then.RemoveAt(then.Count - 1);
              Unref(tail.Target);
              end = m - 1;
            }
          }
          Unref(c.Target);
          // "if (!x) { } else { ... }" reads better as "if (x) { ... }"
          var node = els != null && then.All(n => n is LabelN) ? new IfN(c.Jump, els, null) : new IfN(c.Fall, then, els);
          int follow;
          if (els != null)
          {
            follow = ((GotoN)seq[j - 1]).Target;
            seq.RemoveRange(i, end - i + 1);  // cond, then, goto, label L, else
            seq.Insert(i, node);
          }
          else
          {
            follow = c.Target;
            seq.RemoveRange(i, j - i);        // cond + then (label stays; removed later if unused)
            seq.Insert(i, node);
          }
          StructureBody(then, follow, ref budget);
          if (els != null) StructureBody(els, follow, ref budget);
          changed = true;
        }
      }
    }

    private bool TryStructureSwitch(List<Node> seq, int i, SwitchN sw, Dictionary<int, int> labelPos, ref int budget)
    {
      var fromSwitch = new Dictionary<int, int>();
      foreach (var c in sw.Cases) fromSwitch[c.target] = (fromSwitch.TryGetValue(c.target, out int n) ? n : 0) + 1;
      fromSwitch[sw.Default] = (fromSwitch.TryGetValue(sw.Default, out int nd) ? nd : 0) + 1;
      var pos = new List<(int target, int at)>();
      foreach (var t in fromSwitch.Keys)
      {
        if (!labelPos.TryGetValue(t, out int p) || p <= i) return false;
        if (Refs(t) != fromSwitch[t]) return false;          // case labels are entered only by the switch
        pos.Add((t, p));
      }
      pos.Sort((a, b) => a.at.CompareTo(b.at));
      if (pos[0].at != i + 1) return false;
      // join label after the last case: referenced only from inside the case bodies
      int last = pos[^1].at, end = seq.Count, join = -1;
      for (int k = last + 1; k < seq.Count; k++)
      {
        if (!(seq[k] is LabelN jl)) continue;
        var inside = new Dictionary<int, int>();
        CountRefs(seq.GetRange(i + 1, k - i - 1), inside, null);
        if ((inside.TryGetValue(jl.Off, out int r) ? r : 0) == Refs(jl.Off) && Refs(jl.Off) > 0) { end = k; join = jl.Off; }
        break;
      }
      for (int c = 0; c < pos.Count; c++)
      {
        int a = pos[c].at + 1, b = (c + 1 < pos.Count ? pos[c + 1].at : end) - 1;
        if (!SingleEntry(seq, a, b)) return false;
        // a break that already belongs to an enclosing loop would change meaning inside a switch
        if (a <= b && HasBreak(seq.GetRange(a, b - a + 1))) return false;
      }
      var node = new SwitchBlockN(sw.T);
      for (int c = 0; c < pos.Count; c++)
      {
        int a = pos[c].at + 1, b = c + 1 < pos.Count ? pos[c + 1].at : end;
        var body = seq.GetRange(a, b - a);
        var labels = sw.Cases.Where(x => x.target == pos[c].target).Select(x => "case " + x.value.ToString(CultureInfo.InvariantCulture)).ToList();
        if (pos[c].target == sw.Default) labels.Add("default");
        if (join >= 0) ReplaceJumps(body, -1, join);
        node.Cases.Add((labels, body));
      }
      foreach (var kv in fromSwitch) for (int k = 0; k < kv.Value; k++) Unref(kv.Key);
      seq.RemoveRange(i, end - i);
      seq.Insert(i, node);
      foreach (var cs in node.Cases)
        if (join >= 0) StructureBody(cs.body, join, ref budget); else Structure(cs.body, ref budget);
      return true;
    }

    private static bool HasBreak(List<Node> nodes) =>
      nodes.Any(n => n is JumpOutN j && j.Break || n is IfN f && (HasBreak(f.Then) || (f.Else != null && HasBreak(f.Else))));

    /// <summary>
    /// Structures a branch body whose end flows to label <paramref name="follow"/>: a marker
    /// label at the end lets jumps to the follow inside the body become ifs.
    /// </summary>
    private void StructureBody(List<Node> body, int follow, ref int budget)
    {
      var marker = new LabelN(follow);
      body.Add(marker);
      Structure(body, ref budget);
      int at = body.IndexOf(marker);
      if (at >= 0) body.RemoveAt(at);
    }

    private static bool NextLabel(List<Node> seq, int from, int off)
    {
      for (int i = from; i < seq.Count; i++)
      {
        if (seq[i] is LabelN l) { if (l.Off == off) return true; continue; }
        return false;
      }
      return false;
    }

    /// <summary>Turns gotos to the loop head / exit into continue / break (not inside nested loops).</summary>
    /// <summary>
    /// Whether nodes hold a break or continue of an enclosing loop (outside the loops among them): a loop built
    /// around them would take it.
    /// </summary>
    private static bool HasJumpOut(IEnumerable<Node> nodes)
    {
      foreach (var n in nodes)
      {
        if (n is JumpOutN) return true;
        if (n is IfN f && (HasJumpOut(f.Then) || (f.Else != null && HasJumpOut(f.Else)))) return true;
      }
      return false;
    }

    private void ReplaceJumps(List<Node> body, int top, int exit)
    {
      for (int i = 0; i < body.Count; i++)
      {
        switch (body[i])
        {
          case GotoN g when g.Target == top: body[i] = new JumpOutN(false); Unref(top); break;
          case GotoN g when exit >= 0 && g.Target == exit: body[i] = new JumpOutN(true); Unref(exit); break;
          case CondN c when c.Target == top: body[i] = new IfN(c.Jump, new List<Node> { new JumpOutN(false) }, null); Unref(top); break;
          case CondN c when exit >= 0 && c.Target == exit: body[i] = new IfN(c.Jump, new List<Node> { new JumpOutN(true) }, null); Unref(exit); break;
          case IfN f: ReplaceJumps(f.Then, top, exit); if (f.Else != null) ReplaceJumps(f.Else, top, exit); break;
        }
      }
    }

    // ── printing ────────────────────────────────────────────────────────

    private static string L(int off) => "L_" + off.ToString("X6", CultureInfo.InvariantCulture);

    private void Print(StringBuilder sb, List<Node> nodes, int depth)
    {
      string ind = new string(' ', depth * 4);
      foreach (var n in nodes)
      {
        switch (n)
        {
          case LabelN l: sb.Append(new string(' ', Math.Max(0, depth * 4 - 2))).Append(L(l.Off)).Append(":\n"); break;
          case StmtN s: sb.Append(ind).Append(s.T).Append('\n'); break;
          case RetN r: sb.Append(ind).Append(r.T).Append('\n'); break;
          case GotoN g: sb.Append(ind).Append("goto ").Append(L(g.Target)).Append(";\n"); break;
          case CondN c: sb.Append(ind).Append("if (").Append(c.Jump).Append(") goto ").Append(L(c.Target)).Append(";\n"); break;
          case JumpOutN j: sb.Append(ind).Append(j.Break ? "break;\n" : "continue;\n"); break;
          case SwitchN s:
            sb.Append(ind).Append("switch (").Append(s.T).Append(")\n").Append(ind).Append("{\n");
            foreach (var grp in s.Cases.GroupBy(x => x.target))
            {
              sb.Append(ind).Append("    ");
              foreach (var c in grp) sb.Append("case ").Append(c.value).Append(": ");
              sb.Append("goto ").Append(L(grp.Key)).Append(";\n");
            }
            sb.Append(ind).Append("    default: goto ").Append(L(s.Default)).Append(";\n").Append(ind).Append("}\n");
            break;
          case IfN f:
            sb.Append(ind).Append("if (").Append(f.Cond).Append(")\n").Append(ind).Append("{\n");
            Print(sb, f.Then, depth + 1);
            sb.Append(ind).Append("}\n");
            if (f.Else != null)
            {
              if (f.Else.Count == 1 && f.Else[0] is IfN elif)
              {
                sb.Append(ind).Append("else ");
                var tmp = new StringBuilder();
                Print(tmp, f.Else, depth);
                sb.Append(tmp.ToString().TrimStart());
              }
              else
              {
                sb.Append(ind).Append("else\n").Append(ind).Append("{\n");
                Print(sb, f.Else, depth + 1);
                sb.Append(ind).Append("}\n");
              }
            }
            break;
          case SwitchBlockN swb:
            sb.Append(ind).Append("switch (").Append(swb.T).Append(")\n").Append(ind).Append("{\n");
            foreach (var (labels, body) in swb.Cases)
            {
              foreach (var l in labels) sb.Append(ind).Append("    ").Append(l).Append(":\n");
              Print(sb, body, depth + 2);
            }
            sb.Append(ind).Append("}\n");
            break;
          case LoopN lp:
            if (lp.DoWhile)
            {
              sb.Append(ind).Append("do\n").Append(ind).Append("{\n");
              Print(sb, lp.Body, depth + 1);
              sb.Append(ind).Append("} while (").Append(lp.Cond).Append(");\n");
            }
            else
            {
              sb.Append(ind).Append("while (").Append(lp.Cond ?? "true").Append(")\n").Append(ind).Append("{\n");
              Print(sb, lp.Body, depth + 1);
              sb.Append(ind).Append("}\n");
            }
            break;
        }
      }
    }
  }
}
