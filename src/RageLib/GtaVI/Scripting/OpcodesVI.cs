/**********************************************************************\

 RageLib - SparkIV
 GTA VI script opcodes: lengths, operand layouts, names and semantics.

 Derived from the game's script interpreter (one handler per opcode, 530
 opcodes): lengths by tracing how far each handler advances the program
 counter; meanings by running every handler in an emulator against a
 synthetic VM state (stack contents, operands and memory chosen so that each
 result can be traced back to its inputs) and by reading the handlers.
 This is format knowledge (like the GTA IV opcode list), not key data.

 VM model (see docs/gtavi-script-bytecode-findings.md):
   - an operand stack of 8-byte slots; vectors take 2 slots (4 floats);
   - arg[i]   = the function's arguments (top of the caller's stack);
   - local[i] = locals on a separate local stack (4 slots + ENTER's extra);
   - objects are reached through pointers; field ops add a fixed base
     (0, 8 or 0x18) to the operand offset;
   - globals are addressed as (block index, byte offset).

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU General Public License as published by
 the Free Software Foundation, either version 3 of the License, or
 (at your option) any later version.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU General Public License for more details.

\**********************************************************************/

using System.Collections.Generic;

namespace RageLib.GtaVI.Scripting
{
  /// <summary>What an opcode does (drives the decompiler).</summary>
  public enum OpKindVI : byte
  {
    Unknown, Nop,
    PushArg, PushArgs, StoreArg, StoreArgs, ArgAddr,
    PushLocal, PushLocals, StoreLocal, StoreLocals, LocalAddr, StoreLocalKeep,
    PushConst, Dup, DupN, Pick, Drop, DropN,
    LoadField, ThisField, LoadFieldN, FieldAddr, StoreField, StoreFieldN, StoreFieldSlots,
    StackExtract, StackExtractN, Deref, DerefN, StorePtr,
    Binary, Unary, Compare, Func, Select, SelectImm,
    Jump, JumpIf, JumpCmp, Switch,
    Enter, Call, VCall, Native, Return,
    IncVar, IncField,
    ArrayCount, ArrayLoad, ArrayLoadN, ArrayAddr, ArrayStore, ArrayStoreN,
    GlobalLoad, GlobalLoadN, GlobalAddr, GlobalStoreN,
    StaticLoad, StaticLoadN, StaticAddr, StaticStore, StaticStoreN,
    AllocTemp, Alloca, IndexPtr, StackAddr, MemZero, MemEq, TypeOp,
    NewObject, StoreTyped, Interop, Unbox, FuncRef, VFuncRef, InteropNew, CallIndirect,
  }

  /// <summary>Semantics of one opcode.</summary>
  public sealed class OpSpecVI
  {
    public string Name = "";
    public OpKindVI Kind;
    /// <summary>Fixed stack effect (slots) where the kind does not compute it from operands.</summary>
    public int Pop, Push;
    /// <summary>Implicit index or constant (-1 = taken from the operand).</summary>
    public long Index = -1;
    /// <summary>Field base added to the operand offset.</summary>
    public int Base;
    /// <summary>Value size in bytes (1, 2, 4, 8; 16 = vector, 2 slots).</summary>
    public int Size = 8;
    public bool Signed;
    /// <summary>Size in bytes of the index/offset operand (1, 2 or 4).</summary>
    public int Wide = 1;
    /// <summary>Operator symbol, function name or format.</summary>
    public string Sym = "";
    /// <summary>Operand type: i(nt32) u(int32) l(ong) L(ulong) f(loat) d(ouble) v(ector).</summary>
    public char Type = 'i';
    public bool IsArg;
    public int Delta;
    public bool Post;
    /// <summary>Jump condition for JumpIf: true = jump when zero.</summary>
    public bool WhenZero;
  }

  /// <summary>GTA VI script opcode metadata (build 0.1.x Scarlett).</summary>
  public static class OpcodesVI
  {
    public const int Count = 530;
    public const int Native = 139;
    public const int Return = 144;
    public const int Enter = 131;

    /// <summary>Instruction length in bytes (2-byte opcode word + operands); 0 = unknown.</summary>
    public static readonly byte[] Length = {
      2, 3, 2, 2, 2, 2, 2, 4, 4, 3, 4, 3, 3, 2, 2, 2, 2, 2, 2, 2, 4, 4, 3, 3, 2, 2, 2, 2, 2, 2, 2, 4,
      3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 6, 6, 10, 6, 18, 3, 6, 2, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
      4, 3, 3, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4, 4, 5, 3, 3, 3, 3, 3, 3, 3, 3, 4, 3, 4, 4, 4, 4, 4, 4,
      5, 4, 3, 3, 3, 3, 3, 3, 4, 4, 4, 3, 3, 3, 3, 3, 4, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4, 4, 5, 7, 7,
      2, 3, 3, 3, 4, 7, 5, 8, 6, 5, 4, 8, 6, 7, 4, 3, 2, 2, 3, 3, 2, 3, 6, 7, 2, 6, 2, 2, 6, 3, 10, 6,
      3, 6, 6, 3, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
      6, 6, 6, 6, 6, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
      2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 4, 10, 18, 2, 2, 2, 2, 2, 2, 4, 2, 2, 2, 2, 2, 3, 2, 2, 2, 2, 2, 2,
      2, 2, 2, 3, 3, 3, 3, 3, 3, 2, 3, 3, 3, 3, 3, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
      2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
      2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
      2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 4, 4, 4, 3, 6, 2, 4, 7, 6, 3, 4, 4, 6, 2, 2, 2, 2,
      2, 2, 2, 2, 2, 2, 2, 2, 3, 4, 6, 4, 4, 6, 6, 9, 8, 4, 5, 4, 4, 4, 4, 4, 4, 6, 4, 6, 6, 6, 6, 6,
      6, 8, 4, 4, 4, 4, 4, 4, 6, 4, 7, 7, 7, 7, 7, 7, 9, 7, 4, 4, 4, 4, 4, 6, 4, 4, 4, 4, 4, 6, 7, 7,
      7, 7, 9, 7, 7, 7, 7, 7, 7, 9, 7, 9, 2, 6, 6, 6, 6, 4, 4, 2, 3, 2, 3, 3, 3, 2, 2, 2, 2, 2, 2, 2,
      2, 2, 2, 2, 2, 2, 2, 2, 2, 14, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 7, 7, 4, 7, 8, 2, 7, 7, 8, 8, 4,
      4, 4, 4, 2, 6, 8, 7, 7, 6, 2, 6, 6, 2, 2, 2, 6, 6, 7,
    };

    /// <summary>
    /// Operand layout per opcode: a sequence of fields "u1", "s1", "u2", "s2", "u4", "s4"
    /// (unsigned/signed, size in bytes) in operand order.
    /// </summary>
    public static readonly string[] Operands = {
      "", "u1", "", "", "", "", "", "u1u1", "u1u1", "u1", "u1u1", "u1", "u1", "", "", "",
      "", "", "", "", "u1u1", "u1u1", "u1", "u1", "", "", "", "", "", "", "", "u1u1",
      "u1", "", "", "", "", "", "", "", "", "", "", "", "", "u1", "u4", "u4",
      "u4u4", "u1u1u1u1", "u4u4u4u4", "u1", "u4", "", "u1", "u1", "u1", "u1", "u1", "u1", "u1", "u1", "u1", "u1",
      "u1u1", "u1", "u1", "u1", "u1", "u1", "u1", "u1", "u1u1", "u1u1", "u1u1", "u1u1", "u1u1", "u1u1", "u1u1", "u1u1u1",
      "u1", "u1", "u1", "u1", "u1", "u1", "u1", "u1", "u1u1", "u1", "u1u1", "u1u1", "u1u1", "u1u1", "u1u1", "u1u1",
      "u1u1u1", "u1u1", "u1", "u1", "u1", "u1", "u1", "u1", "u1u1", "u1u1", "u1u1", "u1", "u1", "u1", "u1", "u1",
      "u1u1", "u1", "u1", "u1", "u1", "u1", "u1u1", "u1u1", "u1u1", "u1u1", "u1u1", "u1u1", "u1u1", "u1u1u1", "u1u4", "u4u1",
      "", "u1", "u1", "u1", "u1u1", "u1u4", "u1u2", "u1u4u1", "u1u2u1", "u1u1u1", "u2", "u4u1u1", "u2u2", "u4u1", "u1u1", "u1",
      "", "", "u1", "u1", "", "u1", "u4", "u4u1", "", "u4", "", "", "s4", "s1", "u4u4", "s4",
      "s1", "s4", "s4", "s1", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4",
      "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4", "s4",
      "s4", "s4", "s4", "s4", "s4", "", "", "", "", "", "", "", "", "", "", "",
      "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "",
      "", "", "", "", "", "", "", "", "", "", "u1u1", "u4u4", "u4u4u4u4", "", "", "",
      "", "", "", "u2", "", "", "", "", "", "u1", "", "", "", "", "", "",
      "", "", "", "u1", "u1", "u1", "u1", "u1", "u1", "", "u1", "u1", "u1", "u1", "u1", "u1",
      "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "",
      "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "",
      "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "",
      "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "",
      "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "",
      "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "u2",
      "u1u1", "u2", "u1", "u4", "", "u1u1", "u4u1", "u4", "u1", "u2", "u2", "u4", "", "", "", "",
      "", "", "", "", "", "", "", "", "u1", "u2", "u2u2", "u2", "u2", "u2u2", "u1u2u1", "u1u4u1u1",
      "u4u2", "u2", "u2u1", "u2", "u2", "u2", "u2", "u2", "u2", "u2u2", "u2", "u2u2", "u2u2", "u2u2", "u2u2", "u2u2",
      "u2u2", "u2u2u2", "u2", "u2", "u2", "u2", "u2", "u2", "u2u2", "u2", "u1u4", "u1u4", "u1u4", "u1u4", "u1u4", "u1u4",
      "u1u4u2", "u1u4", "u2", "u2", "u2", "u2", "u2", "u2u2", "u2", "u2", "u2", "u2", "u2", "u2u2", "u1u4", "u1u4",
      "u1u4", "u1u4", "u1u4u2", "u1u4", "u1u4", "u1u4", "u1u4", "u1u4", "u1u4", "u1u4u2", "u1u4", "u1u4u2", "", "u2u2", "u2u2", "u2u2",
      "u2u2", "u2", "u2", "", "", "", "u1", "u1", "u1", "", "", "", "", "", "", "",
      "", "", "", "", "", "", "", "", "", "u4u4u4", "u1", "u1", "u1", "u1", "u1", "u1",
      "u1", "u1", "u1", "u1", "u1", "u1u4", "u1u4", "u1u1", "u1u4", "u1u1u1u1u1u1", "", "u1u1u1u1u1", "u1u1u1u1u1", "u1u1u1u1u1u1", "u1u1u1u1u1u1", "u1u1",
      "u1u1", "u1u1", "u1u1", "", "u1u1u1u1", "u1u1u1u1u1u1", "u1u1u1u1u1", "u1u1u1u1u1", "u1u1u1u1", "", "u1u1u1u1", "u1u1u1u1", "", "", "", "u1u1u1u1",
      "u1u1u1u1", "u1u1u1u1u1",
    };

    /// <summary>Semantics per opcode.</summary>
    public static readonly OpSpecVI[] Spec = Build();

    public static string Name(int opcode) =>
      opcode >= 0 && opcode < Count && Spec[opcode] != null && Spec[opcode].Name.Length > 0 ? Spec[opcode].Name : "OP_" + opcode.ToString("D3");

    // ── table ───────────────────────────────────────────────────────────

    private static OpSpecVI[] Build()
    {
      var t = new OpSpecVI[Count];
      void D(int op, string name, OpKindVI kind, int pop = 0, int push = 0, long index = -1, int bas = 0, int size = 8,
             bool signed = false, int wide = 1, string sym = "", char type = 'i', bool isArg = false, int delta = 0, bool post = false, bool whenZero = false)
        => t[op] = new OpSpecVI { Name = name, Kind = kind, Pop = pop, Push = push, Index = index, Base = bas, Size = size, Signed = signed,
                                  Wide = wide, Sym = sym, Type = type, IsArg = isArg, Delta = delta, Post = post, WhenZero = whenZero };
      string[] small = { "S8", "U8", "S16", "U16" };
      int[] smallSize = { 1, 1, 2, 2 };
      bool[] smallSigned = { true, false, true, false };

      D(0, "NOP", OpKindVI.Nop);
      // args
      D(1, "PUSH_ARG", OpKindVI.PushArg);
      for (int i = 0; i < 5; i++) D(2 + i, "PUSH_ARG_" + i, OpKindVI.PushArg, index: i);
      D(7, "PUSH_ARGS", OpKindVI.PushArgs); D(8, "PUSH_ARGS_X", OpKindVI.PushArgs);
      D(9, "STORE_ARG", OpKindVI.StoreArg); D(10, "STORE_ARGS", OpKindVI.StoreArgs);
      D(11, "ARG_ADDR", OpKindVI.ArgAddr);
      // locals
      D(12, "PUSH_LOCAL", OpKindVI.PushLocal);
      for (int i = 0; i < 7; i++) D(13 + i, "PUSH_LOCAL_" + i, OpKindVI.PushLocal, index: i);
      D(20, "PUSH_LOCALS", OpKindVI.PushLocals); D(21, "PUSH_LOCALS_X", OpKindVI.PushLocals);
      D(22, "LOCAL_ADDR", OpKindVI.LocalAddr);
      D(23, "STORE_LOCAL", OpKindVI.StoreLocal);
      for (int i = 0; i < 7; i++) D(24 + i, "STORE_LOCAL_" + i, OpKindVI.StoreLocal, index: i);
      D(31, "STORE_LOCALS", OpKindVI.StoreLocals);
      D(32, "STORE_LOCAL_KEEP", OpKindVI.StoreLocalKeep);
      // constants
      for (int i = 0; i < 10; i++) D(33 + i, "PUSH_" + i, OpKindVI.PushConst, push: 1, index: i, sym: "imm");
      D(43, "PUSH_M1", OpKindVI.PushConst, push: 1, index: -1, sym: "imm");
      D(44, "PUSH_F1", OpKindVI.PushConst, push: 1, sym: "f1");
      D(45, "PUSH_U8", OpKindVI.PushConst, push: 1, sym: "u8");
      D(46, "PUSH_U32", OpKindVI.PushConst, push: 1, sym: "u32");
      D(47, "PUSH_F32", OpKindVI.PushConst, push: 1, sym: "f32");
      D(48, "PUSH_U64", OpKindVI.PushConst, push: 1, sym: "u64");
      D(49, "PUSH_U8x4", OpKindVI.PushConst, push: 4, sym: "u8x4");
      D(50, "PUSH_U32x4", OpKindVI.PushConst, push: 4, sym: "u32x4");
      D(51, "PUSH_BIT", OpKindVI.PushConst, push: 1, sym: "bit");
      D(52, "OP_052", OpKindVI.Func, 0, 1, sym: "op_052");
      // stack
      D(53, "DUP", OpKindVI.Dup); D(54, "DUP_N", OpKindVI.DupN); D(55, "PICK", OpKindVI.Pick);
      // fields, base 8 (objects), u8 offset
      for (int i = 0; i < 4; i++) D(56 + i, "LOAD_" + small[i] + "_O", OpKindVI.LoadField, 1, 1, bas: 8, size: smallSize[i], signed: smallSigned[i]);
      D(60, "LOAD_32_O", OpKindVI.LoadField, 1, 1, bas: 8, size: 4);
      D(61, "THIS_LOAD_32_O", OpKindVI.ThisField, 0, 1, bas: 8, size: 4);
      D(62, "LOAD_64_O", OpKindVI.LoadField, 1, 1, bas: 8, size: 8);
      D(63, "THIS_LOAD_64_O", OpKindVI.ThisField, 0, 1, bas: 8, size: 8);
      D(64, "LOAD_N_O", OpKindVI.LoadFieldN, bas: 8);
      D(65, "FIELD_ADDR_O", OpKindVI.FieldAddr, 1, 1, bas: 8);
      // fields, base 0x18
      for (int i = 0; i < 4; i++) D(66 + i, "LOAD_" + small[i] + "_X", OpKindVI.LoadField, 1, 1, bas: 0x18, size: smallSize[i], signed: smallSigned[i]);
      D(70, "LOAD_32_X", OpKindVI.LoadField, 1, 1, bas: 0x18, size: 4);
      D(71, "LOAD_64_X", OpKindVI.LoadField, 1, 1, bas: 0x18, size: 8);
      D(72, "LOAD_N_X", OpKindVI.LoadFieldN, bas: 0x18);
      // part of a struct value on the stack
      for (int i = 0; i < 4; i++) D(73 + i, "EXTRACT_" + small[i], OpKindVI.StackExtract, size: smallSize[i], signed: smallSigned[i]);
      D(77, "EXTRACT_32", OpKindVI.StackExtract, size: 4);
      D(78, "EXTRACT_64", OpKindVI.StackExtract, size: 8);
      D(79, "EXTRACT_N", OpKindVI.StackExtractN);
      // fields, base 0 (plain pointers)
      for (int i = 0; i < 4; i++) D(80 + i, "LOAD_" + small[i], OpKindVI.LoadField, 1, 1, size: smallSize[i], signed: smallSigned[i]);
      D(84, "LOAD_32", OpKindVI.LoadField, 1, 1, size: 4);
      D(85, "THIS_LOAD_32", OpKindVI.ThisField, 0, 1, size: 4);
      D(86, "LOAD_64", OpKindVI.LoadField, 1, 1, size: 8);
      D(87, "THIS_LOAD_64", OpKindVI.ThisField, 0, 1, size: 8);
      D(88, "LOAD_N", OpKindVI.LoadFieldN);
      D(89, "FIELD_ADDR", OpKindVI.FieldAddr, 1, 1);
      // stores
      void Stores(int first, int bas, string sfx, bool slots)
      {
        int[] sz = { 1, 2, 4, 8, 8 };
        string[] nm = { "8", "16", "32", "64", "64R" };
        for (int i = 0; i < 5; i++) D(first + i, "STORE_" + nm[i] + sfx, OpKindVI.StoreField, 2, 0, bas: bas, size: sz[i]);
        D(first + 5, "STORE_N" + sfx, OpKindVI.StoreFieldN, bas: bas);
        if (slots)
        {
          D(first + 6, "STORE_N32" + sfx, OpKindVI.StoreFieldSlots, bas: bas, size: 4);
          D(first + 7, "STORE_N64" + sfx, OpKindVI.StoreFieldSlots, bas: bas, size: 8);
        }
      }
      Stores(99, 8, "_O", true);
      Stores(107, 0x18, "_X", false);
      Stores(113, 0, "", true);
      D(126, "FUNC_REF", OpKindVI.FuncRef, 0, 1);            // delegate to a function: u8 program, u32 code offset
      D(127, "VFUNC_REF", OpKindVI.VFuncRef, 1, 1, wide: 1); // delegate to a virtual method of the object on the stack: u32 interface, u8 slot
      D(400, "VFUNC_REF_W", OpKindVI.VFuncRef, 1, 1, wide: 2);
      D(128, "DROP", OpKindVI.Drop); D(129, "DROP_N", OpKindVI.DropN);
      D(130, "OP_130", OpKindVI.Nop);
      D(131, "ENTER", OpKindVI.Enter); D(132, "ENTER_X", OpKindVI.Enter);
      D(133, "CALL", OpKindVI.Call, wide: 4); D(134, "CALL_S", OpKindVI.Call, wide: 2);
      D(135, "VCALL_L", OpKindVI.VCall, wide: 4); D(136, "VCALL", OpKindVI.VCall, wide: 2); D(137, "VCALL_S", OpKindVI.VCall, wide: 1);
      // 138 / 367: engine interop on a u16 id (argument count comes from an engine table)
      D(138, "INTEROP", OpKindVI.Interop, sym: "interop");
      D(139, "NATIVE", OpKindVI.Native);
      // type ops: u32 = global type id (types of all loaded programs and the engine)
      D(141, "CAST", OpKindVI.TypeOp, 1, 1, sym: "cast"); D(142, "CAST_S", OpKindVI.TypeOp, 1, 1, sym: "cast");
      D(144, "RETURN", OpKindVI.Return, index: 0); D(145, "RETURN_1", OpKindVI.Return, index: 1); D(146, "RETURN_N", OpKindVI.Return);
      D(147, "OP_147", OpKindVI.Func, 1, 1, sym: "op_147");
      D(148, "ARRAY_STORE_64R", OpKindVI.ArrayStore, 3, 0, size: 8);
      D(150, "BOX", OpKindVI.TypeOp, 1, 1, sym: "box"); D(151, "NEW_OBJECT", OpKindVI.NewObject, sym: "new");
      D(153, "NEW", OpKindVI.TypeOp, 0, 1, sym: "new");
      D(154, "ARRAY_LOAD_64", OpKindVI.ArrayLoad, 2, 1, size: 8);
      D(155, "ARRAY_ADDR", OpKindVI.ArrayAddr, 2, 1);
      // jumps (target = instruction offset + 2 + relative operand)
      D(156, "JMP", OpKindVI.Jump, wide: 4); D(157, "JMP_S", OpKindVI.Jump, wide: -1);
      D(158, "SWITCH", OpKindVI.Switch, 1, 0);
      D(159, "JZ", OpKindVI.JumpIf, 1, 0, wide: 4, whenZero: true); D(160, "JZ_S", OpKindVI.JumpIf, 1, 0, wide: -1, whenZero: true);
      D(161, "JZ_64", OpKindVI.JumpIf, 1, 0, wide: 4, whenZero: true);
      D(162, "JNZ", OpKindVI.JumpIf, 1, 0, wide: 4); D(163, "JNZ_S", OpKindVI.JumpIf, 1, 0, wide: -1); D(164, "JNZ_64", OpKindVI.JumpIf, 1, 0, wide: 4);
      char[] t4 = { 'i', 'l', 'f', 'd' };
      char[] t6 = { 'i', 'u', 'l', 'L', 'f', 'd' };
      string Tn(char c) => c switch { 'i' => "I", 'u' => "U", 'l' => "L", 'L' => "UL", 'f' => "F", 'd' => "D", _ => "" };
      for (int i = 0; i < 4; i++) D(165 + i, "JEQ_" + Tn(t4[i]), OpKindVI.JumpCmp, 2, 0, wide: 4, sym: "==", type: t4[i]);
      for (int i = 0; i < 4; i++) D(169 + i, "JNE_" + Tn(t4[i]), OpKindVI.JumpCmp, 2, 0, wide: 4, sym: "!=", type: t4[i]);
      string[] rel = { ">", ">=", "<", "<=" };
      string[] reln = { "GT", "GE", "LT", "LE" };
      for (int r = 0; r < 4; r++)
        for (int i = 0; i < 6; i++) D(173 + r * 6 + i, "J" + reln[r] + "_" + Tn(t6[i]), OpKindVI.JumpCmp, 2, 0, wide: 4, sym: rel[r], type: t6[i]);
      D(197, "NOT", OpKindVI.Unary, 1, 1, sym: "!{0}"); D(198, "NOT_64", OpKindVI.Unary, 1, 1, sym: "!{0}", type: 'l');
      D(199, "BOOL", OpKindVI.Compare, 1, 1, sym: "!=0"); D(200, "BOOL_64", OpKindVI.Compare, 1, 1, sym: "!=0", type: 'l');
      for (int i = 0; i < 4; i++) D(201 + i, "EQ_" + Tn(t4[i]), OpKindVI.Compare, 2, 1, sym: "==", type: t4[i]);
      for (int i = 0; i < 6; i++) D(205 + i, "GT_" + Tn(t6[i]), OpKindVI.Compare, 2, 1, sym: ">", type: t6[i]);
      for (int i = 0; i < 6; i++) D(211 + i, "LT_" + Tn(t6[i]), OpKindVI.Compare, 2, 1, sym: "<", type: t6[i]);
      for (int i = 0; i < 4; i++) D(217 + i, "NE_" + Tn(t4[i]), OpKindVI.Compare, 2, 1, sym: "!=", type: t4[i]);
      for (int i = 0; i < 6; i++) D(221 + i, "GE_" + Tn(t6[i]), OpKindVI.Compare, 2, 1, sym: ">=", type: t6[i]);
      for (int i = 0; i < 6; i++) D(227 + i, "LE_" + Tn(t6[i]), OpKindVI.Compare, 2, 1, sym: "<=", type: t6[i]);
      D(233, "SELECT", OpKindVI.Select, 3, 1);
      D(234, "SELECT_U8", OpKindVI.SelectImm, 1, 1, size: 1); D(235, "SELECT_U32", OpKindVI.SelectImm, 1, 1, size: 4);
      D(236, "SELECT_U64", OpKindVI.SelectImm, 1, 1, size: 8);
      for (int i = 0; i < 4; i++) D(237 + i, "DEREF_" + small[i], OpKindVI.Deref, 1, 1, size: smallSize[i], signed: smallSigned[i]);
      D(241, "DEREF_32", OpKindVI.Deref, 1, 1, size: 4); D(242, "DEREF_64", OpKindVI.Deref, 1, 1, size: 8);
      D(243, "DEREF_N", OpKindVI.DerefN);
      { int[] sz = { 1, 2, 4, 8, 8 }; string[] nm = { "8", "16", "32", "64", "64R" };
        for (int i = 0; i < 5; i++) D(244 + i, "STORE_PTR_" + nm[i], OpKindVI.StorePtr, 2, 0, size: sz[i]); }
      // arithmetic
      for (int i = 0; i < 4; i++) D(250 + i, "ADD_" + Tn(t4[i]), OpKindVI.Binary, 2, 1, sym: "+", type: t4[i]);
      for (int i = 0; i < 4; i++) D(254 + i, "SUB_" + Tn(t4[i]), OpKindVI.Binary, 2, 1, sym: "-", type: t4[i]);
      D(258, "INC", OpKindVI.Unary, 1, 1, sym: "{0} + 1");
      D(259, "INC_ARG", OpKindVI.IncVar, isArg: true, delta: 1); D(260, "INC_LOCAL", OpKindVI.IncVar, delta: 1);
      D(261, "INC_FIELD_O", OpKindVI.IncField, 1, 0, bas: 8, delta: 1); D(262, "INC_FIELD", OpKindVI.IncField, 1, 0, delta: 1);
      D(263, "POSTINC_ARG", OpKindVI.IncVar, isArg: true, delta: 1, post: true); D(264, "POSTINC_LOCAL", OpKindVI.IncVar, delta: 1, post: true);
      D(265, "DEC", OpKindVI.Unary, 1, 1, sym: "{0} - 1");
      D(266, "DEC_ARG", OpKindVI.IncVar, isArg: true, delta: -1); D(267, "DEC_LOCAL", OpKindVI.IncVar, delta: -1);
      D(268, "DEC_FIELD_O", OpKindVI.IncField, 1, 0, bas: 8, delta: -1); D(269, "DEC_FIELD", OpKindVI.IncField, 1, 0, delta: -1);
      D(270, "POSTDEC_ARG", OpKindVI.IncVar, isArg: true, delta: -1, post: true); D(271, "POSTDEC_LOCAL", OpKindVI.IncVar, delta: -1, post: true);
      for (int i = 0; i < 4; i++) D(272 + i, "MUL_" + Tn(t4[i]), OpKindVI.Binary, 2, 1, sym: "*", type: t4[i]);
      char[] tint = { 'i', 'u', 'l', 'L' };
      for (int i = 0; i < 4; i++) D(276 + i, "DIV_" + Tn(tint[i]), OpKindVI.Binary, 2, 1, sym: "/", type: tint[i]);
      D(280, "DIV_F", OpKindVI.Binary, 2, 1, sym: "/", type: 'f'); D(281, "DIV_D", OpKindVI.Binary, 2, 1, sym: "/", type: 'd');
      for (int i = 0; i < 4; i++) D(282 + i, "MOD_" + Tn(tint[i]), OpKindVI.Binary, 2, 1, sym: "%", type: tint[i]);
      D(286, "FMOD", OpKindVI.Func, 2, 1, sym: "fmod", type: 'f'); D(287, "FMOD_D", OpKindVI.Func, 2, 1, sym: "fmod", type: 'd');
      D(288, "AND", OpKindVI.Binary, 2, 1, sym: "&"); D(289, "AND_64", OpKindVI.Binary, 2, 1, sym: "&", type: 'l');
      D(290, "OR", OpKindVI.Binary, 2, 1, sym: "|"); D(291, "OR_64", OpKindVI.Binary, 2, 1, sym: "|", type: 'l');
      D(292, "XOR", OpKindVI.Binary, 2, 1, sym: "^"); D(293, "XOR_64", OpKindVI.Binary, 2, 1, sym: "^", type: 'l');
      D(294, "BNOT", OpKindVI.Unary, 1, 1, sym: "~{0}"); D(295, "BNOT_64", OpKindVI.Unary, 1, 1, sym: "~{0}", type: 'l');
      D(296, "SHL", OpKindVI.Binary, 2, 1, sym: "<<"); D(297, "SHL_64", OpKindVI.Binary, 2, 1, sym: "<<", type: 'l');
      D(298, "SAR", OpKindVI.Binary, 2, 1, sym: ">>"); D(299, "SHR", OpKindVI.Binary, 2, 1, sym: ">>", type: 'u');
      D(300, "SAR_64", OpKindVI.Binary, 2, 1, sym: ">>", type: 'l'); D(301, "SHR_64", OpKindVI.Binary, 2, 1, sym: ">>", type: 'L');
      D(302, "NEG", OpKindVI.Unary, 1, 1, sym: "-{0}"); D(303, "NEG_64", OpKindVI.Unary, 1, 1, sym: "-{0}", type: 'l');
      D(304, "NEG_F", OpKindVI.Unary, 1, 1, sym: "-{0}", type: 'f'); D(305, "NEG_D", OpKindVI.Unary, 1, 1, sym: "-{0}", type: 'd');
      D(306, "ABS", OpKindVI.Func, 1, 1, sym: "abs"); D(307, "ABS_64", OpKindVI.Func, 1, 1, sym: "abs", type: 'l');
      D(308, "ABS_F", OpKindVI.Func, 1, 1, sym: "fabs", type: 'f');
      D(309, "SQRT_F", OpKindVI.Func, 1, 1, sym: "sqrt", type: 'f');
      D(310, "SQR_F", OpKindVI.Func, 1, 1, sym: "sqr", type: 'f');
      D(311, "POW_F", OpKindVI.Func, 2, 1, sym: "pow", type: 'f'); D(312, "POW_D", OpKindVI.Func, 2, 1, sym: "pow", type: 'd');
      D(313, "MATH2_313", OpKindVI.Func, 2, 1, sym: "math_313", type: 'f');
      for (int i = 0; i < 6; i++) D(314 + i, "MATH_" + (314 + i), OpKindVI.Func, 1, 1, sym: "math_" + (314 + i), type: 'f');
      D(320, "MATH2_320", OpKindVI.Func, 2, 1, sym: "math_320", type: 'f');
      char[] tmm = { 'i', 'u', 'l', 'L', 'f' };
      for (int i = 0; i < 5; i++) D(321 + i, "MAX_" + Tn(tmm[i]), OpKindVI.Func, 2, 1, sym: "max", type: tmm[i]);
      for (int i = 0; i < 5; i++) D(326 + i, "MIN_" + Tn(tmm[i]), OpKindVI.Func, 2, 1, sym: "min", type: tmm[i]);
      D(331, "FLOOR_F", OpKindVI.Func, 1, 1, sym: "floor", type: 'f'); D(332, "ROUND_F", OpKindVI.Func, 1, 1, sym: "round", type: 'f');
      D(333, "CEIL_F", OpKindVI.Func, 1, 1, sym: "ceil", type: 'f');
      D(334, "CLAMP", OpKindVI.Func, 3, 1, sym: "clamp"); D(335, "CLAMP_U", OpKindVI.Func, 3, 1, sym: "clamp", type: 'u');
      D(336, "CLAMP_F", OpKindVI.Func, 3, 1, sym: "clamp", type: 'f'); D(337, "LERP_F", OpKindVI.Func, 3, 1, sym: "lerp", type: 'f');
      D(338, "SIGN", OpKindVI.Func, 1, 1, sym: "sign"); D(339, "SIGN_64", OpKindVI.Func, 1, 1, sym: "sign", type: 'l');
      D(340, "SIGN_F", OpKindVI.Func, 1, 1, sym: "sign", type: 'f');
      string[] casts = { "(s8)", "(s8)", "(u8)", "(u8)", "(s16)", "(s16)", "(u16)", "(u16)", "", "(int)", "(int)", "", "(long)", "(long)", "(long)",
                         "(ulong)", "(float)", "(float)", "(float)", "(float)", "(float)", "(double)", "(double)", "(double)", "(double)", "(double)" };
      for (int i = 0; i < casts.Length; i++)
        D(341 + i, casts[i].Length == 0 ? "CONV_" + (341 + i) : "CAST_" + (341 + i), OpKindVI.Unary, 1, 1, sym: casts[i] + "{0}");
      D(349, "NOP_349", OpKindVI.Nop); D(352, "NOP_352", OpKindVI.Nop);
      D(367, "INTEROP_NEW", OpKindVI.InteropNew, sym: "new");
      D(368, "ALLOC_TEMP", OpKindVI.AllocTemp);
      D(370, "NOP_370", OpKindVI.Nop);
      D(371, "UNBOX", OpKindVI.Unbox, sym: "unbox");   // object -> copy of its data (size from the object's type)
      D(372, "ADD_8", OpKindVI.Unary, 1, 1, sym: "{0} + 8");
      D(374, "BOX_N", OpKindVI.TypeOp, 1, 1, sym: "box"); D(375, "STORE_TYPED", OpKindVI.StoreTyped, sym: "store");
      D(377, "MEMZERO", OpKindVI.MemZero, 1, 0); D(378, "MEMEQ", OpKindVI.MemEq, 2, 1);
      D(379, "NEW_ARRAY", OpKindVI.TypeOp, 1, 1, sym: "new_array");
      D(380, "OP_380", OpKindVI.Func, 2, 0, sym: "op_380");
      D(381, "ARRAY_COUNT", OpKindVI.ArrayCount, 1, 1);
      for (int i = 0; i < 4; i++) D(382 + i, "ARRAY_LOAD_" + small[i], OpKindVI.ArrayLoad, 2, 1, size: smallSize[i], signed: smallSigned[i]);
      D(386, "ARRAY_LOAD_32", OpKindVI.ArrayLoad, 2, 1, size: 4);
      D(387, "ARRAY_LOAD_N", OpKindVI.ArrayLoadN, sym: "array_load");
      D(388, "ARRAY_STORE_8", OpKindVI.ArrayStore, 3, 0, size: 1); D(389, "ARRAY_STORE_16", OpKindVI.ArrayStore, 3, 0, size: 2);
      D(390, "ARRAY_STORE_32", OpKindVI.ArrayStore, 3, 0, size: 4); D(391, "ARRAY_STORE_64", OpKindVI.ArrayStore, 3, 0, size: 8);
      D(392, "ARRAY_STORE_N", OpKindVI.ArrayStoreN);
      D(393, "PUSH_LOCAL_W", OpKindVI.PushLocal, wide: 2); D(394, "PUSH_LOCALS_W", OpKindVI.PushLocals, wide: 2);
      D(395, "LOCAL_ADDR_W", OpKindVI.LocalAddr, wide: 2); D(396, "STORE_LOCAL_W", OpKindVI.StoreLocal, wide: 2);
      D(397, "STORE_LOCALS_W", OpKindVI.StoreLocals, wide: 2);
      D(398, "ENTER_W", OpKindVI.Enter);
      D(399, "VCALL_X", OpKindVI.VCall, wide: 4);
      D(402, "ALLOC_TEMP_W", OpKindVI.AllocTemp, wide: 2);
      for (int i = 0; i < 4; i++) D(403 + i, "LOAD_" + small[i] + "_OW", OpKindVI.LoadField, 1, 1, bas: 8, size: smallSize[i], signed: smallSigned[i], wide: 2);
      D(407, "LOAD_32_OW", OpKindVI.LoadField, 1, 1, bas: 8, size: 4, wide: 2);
      D(408, "LOAD_64_OW", OpKindVI.LoadField, 1, 1, bas: 8, size: 8, wide: 2);
      D(409, "LOAD_N_OW", OpKindVI.LoadFieldN, bas: 8, wide: 2);
      D(410, "FIELD_ADDR_OW", OpKindVI.FieldAddr, 1, 1, bas: 8, wide: 2);
      for (int i = 0; i < 4; i++) D(418 + i, "LOAD_" + small[i] + "_W", OpKindVI.LoadField, 1, 1, size: smallSize[i], signed: smallSigned[i], wide: 2);
      D(422, "LOAD_32_W", OpKindVI.LoadField, 1, 1, size: 4, wide: 2);
      D(423, "LOAD_64_W", OpKindVI.LoadField, 1, 1, size: 8, wide: 2);
      D(424, "LOAD_N_W", OpKindVI.LoadFieldN, wide: 2);
      D(425, "FIELD_ADDR_W", OpKindVI.FieldAddr, 1, 1, wide: 2);
      void StoresW(int first, int bas, string sfx)
      {
        int[] sz = { 1, 2, 4, 8, 8 };
        string[] nm = { "8", "16", "32", "64", "64R" };
        for (int i = 0; i < 5; i++) D(first + i, "STORE_" + nm[i] + sfx, OpKindVI.StoreField, 2, 0, bas: bas, size: sz[i], wide: 2);
        D(first + 5, "STORE_N" + sfx, OpKindVI.StoreFieldN, bas: bas, wide: 2);
      }
      StoresW(434, 8, "_OW");
      StoresW(440, 0, "_W");
      // globals: (block u8, offset u32)
      for (int i = 0; i < 4; i++) D(451 + i, "GLOBAL_LOAD_" + small[i], OpKindVI.GlobalLoad, 0, 1, size: smallSize[i], signed: smallSigned[i]);
      D(455, "GLOBAL_LOAD_32", OpKindVI.GlobalLoad, 0, 1, size: 4);
      D(456, "GLOBAL_LOAD_64", OpKindVI.GlobalLoad, 0, 1, size: 8);
      D(457, "GLOBAL_LOAD_N", OpKindVI.GlobalLoadN);
      D(458, "GLOBAL_ADDR", OpKindVI.GlobalAddr, 0, 1);
      D(459, "GLOBAL_STORE_N", OpKindVI.GlobalStoreN);
      D(249, "DEREF_AT", OpKindVI.Nop);   // stack slot S-n = *S-n (handled by the decompiler; no stack change)
      D(470, "ALLOCA", OpKindVI.Alloca, 1, 1);
      D(471, "INDEX_PTR", OpKindVI.IndexPtr, 2, 1);
      D(472, "STACK_ADDR", OpKindVI.StackAddr, 0, 1);
      // vectors (2 slots = 4 floats)
      D(473, "VADD", OpKindVI.Binary, 4, 2, sym: "+", type: 'v'); D(474, "VSUB", OpKindVI.Binary, 4, 2, sym: "-", type: 'v');
      D(475, "VMUL", OpKindVI.Binary, 4, 2, sym: "*", type: 'v'); D(476, "VDIV", OpKindVI.Binary, 4, 2, sym: "/", type: 'v');
      D(477, "VMIN", OpKindVI.Func, 4, 2, sym: "vmin", type: 'v'); D(478, "VMAX", OpKindVI.Func, 4, 2, sym: "vmax", type: 'v');
      D(479, "VCLAMP", OpKindVI.Func, 6, 2, sym: "vclamp", type: 'v'); D(480, "VLERP", OpKindVI.Func, 6, 2, sym: "vlerp", type: 'v');
      D(481, "VSCALE", OpKindVI.Func, 3, 2, sym: "vscale", type: 'v'); D(482, "VMADD", OpKindVI.Func, 6, 2, sym: "vmadd", type: 'v');
      D(483, "VDOT3", OpKindVI.Func, 4, 1, sym: "dot3", type: 'v'); D(484, "VNORMALIZE", OpKindVI.Func, 2, 2, sym: "normalize", type: 'v');
      D(485, "VSPLAT", OpKindVI.Func, 1, 2, sym: "vsplat", type: 'v'); D(486, "VDOT4", OpKindVI.Func, 4, 1, sym: "dot4", type: 'v');
      D(487, "VNORMALIZE3", OpKindVI.Func, 2, 2, sym: "normalize3", type: 'v'); D(488, "VEC3", OpKindVI.Func, 3, 2, sym: "vec3", type: 'v');
      D(489, "PUSH_VEC3", OpKindVI.PushConst, push: 2, sym: "vec3");
      D(490, "PUSH_ARG_V", OpKindVI.PushArg, size: 16); D(491, "STORE_ARG_V", OpKindVI.StoreArg, size: 16);
      D(492, "PUSH_LOCAL_V", OpKindVI.PushLocal, size: 16); D(493, "STORE_LOCAL_V", OpKindVI.StoreLocal, size: 16);
      D(494, "STORE_LOCAL_V_KEEP", OpKindVI.StoreLocalKeep, size: 16);
      D(495, "LOAD_V_O", OpKindVI.LoadField, 1, 2, bas: 8, size: 16); D(496, "STORE_V_O", OpKindVI.StoreField, 3, 0, bas: 8, size: 16);
      D(497, "LOAD_V_X", OpKindVI.LoadField, 1, 2, bas: 0x18, size: 16); D(498, "STORE_V_X", OpKindVI.StoreField, 3, 0, bas: 0x18, size: 16);
      D(499, "LOAD_V", OpKindVI.LoadField, 1, 2, size: 16); D(500, "STORE_V", OpKindVI.StoreField, 3, 0, size: 16);
      D(503, "EXTRACT_V", OpKindVI.StackExtract, size: 16);
      D(504, "GLOBAL_LOAD_V", OpKindVI.GlobalLoad, 0, 2, size: 16);
      D(506, "OP_506", OpKindVI.Func, 2, 1, sym: "op_506");
      // statics of a program: u8 program index (0 = this program, else an import), u16 / u32 byte offset
      string[] sn = { "S8", "U8", "S16", "U16", "32", "64" };
      int[] ssz = { 1, 1, 2, 2, 4, 8 };
      bool[] ssg = { true, false, true, false, false, false };
      for (int i = 0; i < 6; i++)
      {
        D(90 + i, "STATIC_LOAD_" + sn[i], OpKindVI.StaticLoad, size: ssz[i], signed: ssg[i], wide: 2);
        D(426 + i, "STATIC_LOAD_" + sn[i] + "_W", OpKindVI.StaticLoad, size: ssz[i], signed: ssg[i], wide: 4);
      }
      D(96, "STATIC_LOAD_N", OpKindVI.StaticLoadN, wide: 2); D(432, "STATIC_LOAD_N_W", OpKindVI.StaticLoadN, wide: 4);
      D(97, "STATIC_ADDR", OpKindVI.StaticAddr, wide: 2); D(433, "STATIC_ADDR_W", OpKindVI.StaticAddr, wide: 4);
      for (int i = 0; i < 4; i++)
      {
        D(121 + i, "STATIC_STORE_" + sn[i * 2 == 0 ? 1 : i + 2 - (i > 0 ? 0 : 0)], OpKindVI.StaticStore, size: new[] { 1, 2, 4, 8 }[i], wide: 2);
        D(446 + i, "STATIC_STORE_" + new[] { "8", "16", "32", "64" }[i] + "_W", OpKindVI.StaticStore, size: new[] { 1, 2, 4, 8 }[i], wide: 4);
      }
      for (int i = 0; i < 4; i++) t[121 + i].Name = "STATIC_STORE_" + new[] { "8", "16", "32", "64" }[i];
      D(125, "STATIC_STORE_N", OpKindVI.StaticStoreN, wide: 2); D(450, "STATIC_STORE_N_W", OpKindVI.StaticStoreN, wide: 4);
      D(501, "STATIC_LOAD_V_W", OpKindVI.StaticLoad, size: 16, wide: 4); D(502, "STATIC_STORE_V_W", OpKindVI.StaticStore, size: 16, wide: 4);
      // delegate invocation: 467 = one argument (length 2), 468 = u8 argument count (length 3); result size from inference
      D(467, "INVOKE_1", OpKindVI.Unknown, sym: "invoke"); D(468, "INVOKE", OpKindVI.Unknown, sym: "invoke");
      // from their use in the story scripts (stack effect read off the surrounding code; exact semantics open):
      D(140, "CALL_INDIRECT", OpKindVI.CallIndirect);              // u16 slots popped (target + args), u16 slots pushed
      D(461, "CHECK_461", OpKindVI.Nop); D(462, "CHECK_462", OpKindVI.Nop);   // value passes through; failure throws
      D(463, "CHECK_THIS", OpKindVI.Nop); D(464, "CHECK_REF", OpKindVI.Nop);
      D(369, "OP_369", OpKindVI.Func, 1, 2, sym: "op_369");          // one slot in, two out (before RETURN_N 2)
      D(98, "OP_098", OpKindVI.Unknown);                             // effect inferred (a fixed push of 1 made it worse)
      // found by emulation in the story scripts
      D(149, "NEW_DELEGATE", OpKindVI.Func, 0, 1, sym: "new_delegate");
      D(152, "NEW_TASK", OpKindVI.Func, 0, 1, sym: "new_task");
      D(143, "ADD8_AT", OpKindVI.Nop);   // S-n += 8 (object -> its data)
      D(373, "BOX_AT", OpKindVI.Nop);    // S-n = boxed copy of S-n
      for (int op = 0; op < Count; op++)
        t[op] ??= new OpSpecVI { Name = "OP_" + op.ToString("D3"), Kind = OpKindVI.Unknown };
      return t;
    }
  }
}
