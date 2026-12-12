/**********************************************************************\

 RageLib - SparkIV
 The authentication code at the end of a GTA VI slot save.

 The code is the game's own, run from the user's executable: SparkIV ships no key
 and no part of the algorithm. A user must own the game.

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
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace RageLib.GtaVI.Save
{
  /// <summary>
  /// The 32-byte code a slot save ends with, over everything before it. The game computes it with obfuscated code and
  /// a key of its own (a record of its key table, id 4); SparkIV runs that code from the user's executable: the image
  /// is laid out at its preferred address in this process, its C runtime imports bound to Windows', and the three
  /// functions (start with the key, add data, finish) are called. Meant for a process of its own (the window starts
  /// "SparkIV gtavi-save-mac"), since it runs code of the game.
  /// </summary>
  [SupportedOSPlatform("windows")]
  public static unsafe class SaveMac
  {
    private const uint Ok = 0x21A4EEC3; // the functions' success code
    private const ulong KeyId = 4;
    private const ulong KeySize = 0x17A;

    private static readonly object Lock = new object();
    private static ulong s_base;
    private static ulong s_key, s_init, s_update, s_final;

    [DllImport("kernel32", SetLastError = true)] private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Ansi)] private static extern IntPtr LoadLibraryA(string name);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);

    /// <summary>The code over <paramref name="data"/>; the executable is laid out on the first call.</summary>
    public static byte[] Compute(SaveExecutable exe, ReadOnlySpan<byte> data)
    {
      lock (Lock)
      {
        if (s_base == 0) Load(exe);
        var init = (delegate* unmanaged<ulong, ulong*, uint>)s_init;
        var update = (delegate* unmanaged<ulong, byte*, ulong, uint>)s_update;
        var final = (delegate* unmanaged<ulong, byte*, uint>)s_final;
        ulong context = 0;
        if (init(s_key, &context) != Ok) throw new InvalidOperationException("The game's save code did not start.");
        var result = new byte[32];
        fixed (byte* d = data)
        fixed (byte* r = result)
        {
          if (update(context, d, (ulong)data.Length) != Ok) throw new InvalidOperationException("The game's save code failed.");
          if (final(context, r) != Ok) throw new InvalidOperationException("The game's save code did not finish.");
        }
        return result;
      }
    }

    private static void Load(SaveExecutable exe)
    {
      byte[] d = exe.Data;
      // the key: record {0, 4, pointer, 0x17A}; its kind is checked by the start function (cmp eax, kind)
      long keyAt = exe.FindKey(0, (uint)KeyId, KeySize);
      if (keyAt < 0) throw new InvalidDataException("The save code's key is not in this executable.");
      uint kind = BitConverter.ToUInt32(d, (int)keyAt);
      var cmp = new byte[5];
      cmp[0] = 0x3D;
      BitConverter.TryWriteBytes(cmp.AsSpan(1), kind);
      var kindChecks = new System.Collections.Generic.List<long>();
      foreach (long at in exe.FindInCode(cmp)) kindChecks.Add(exe.Rva(at));
      if (kindChecks.Count == 0) throw new InvalidDataException("The save code's start function was not found.");

      // the start function is called by a thunk "call init; cmp eax, Ok" and checks the kind near its top; in the
      // thunk's object the next two such calls (each in a thunk of its own right after it) are add-data and finish
      long initRva = -1, updateRva = -1, finalRva = -1;
      foreach (long at in exe.FindInCode(new byte[] { 0x3D, 0xC3, 0xEE, 0xA4, 0x21 }))
      {
        long thunkCall = at - 5;
        if (thunkCall < 0 || d[thunkCall] != 0xE8) continue;
        long target = exe.RelTarget(thunkCall + 1);
        if (!kindChecks.Exists(c => c >= target && c < target + 0x100)) continue;
        initRva = target;
        long next = -1, last = -1;
        for (long o = thunkCall + 10; o < thunkCall + 0x60 && last < 0; o++)
        {
          if (d[o] != 0xE8 || d[o + 5] != 0x3D || BitConverter.ToUInt32(d, (int)o + 6) != Ok) continue;
          long called = exe.RelTarget(o + 1);
          if (next < 0) next = called; else last = called;
        }
        if (next > 0 && last > 0 && next != initRva && last != initRva && next != last)
        {
          updateRva = next;
          finalRva = last;
          break;
        }
      }
      if (updateRva < 0 || finalRva < 0) throw new InvalidDataException("The save code's functions were not found.");

      Map(exe);
      s_key = s_base + (ulong)exe.Rva(keyAt);
      s_init = s_base + (ulong)initRva;
      s_update = s_base + (ulong)updateRva;
      s_final = s_base + (ulong)finalRva;
    }

    /// <summary>Lays the image out at its preferred base (the code holds absolute addresses) and binds its imports.</summary>
    private static void Map(SaveExecutable exe)
    {
      byte[] d = exe.Data;
      IntPtr at = VirtualAlloc((IntPtr)(long)exe.ImageBase, (UIntPtr)exe.SizeOfImage, 0x3000, 0x40);
      if (at != (IntPtr)(long)exe.ImageBase)
        throw new InvalidOperationException("The executable's address is taken in this process (" + Marshal.GetLastWin32Error() + ").");
      ulong b = exe.ImageBase;
      Marshal.Copy(d, 0, (IntPtr)(long)b, (int)exe.SizeOfHeaders);
      foreach (var s in exe.Sections)
      {
        int length = (int)Math.Min(s.RawSize, Math.Max(s.VirtualSize, s.RawSize));
        if (length > 0 && s.Raw + length <= d.Length) Marshal.Copy(d, (int)s.Raw, (IntPtr)(long)(b + s.Rva), length);
      }

      // imports: the C runtime's from Windows' own; anything else ends in int3 (the save code calls none of it)
      IntPtr trap = VirtualAlloc(IntPtr.Zero, (UIntPtr)0x1000, 0x3000, 0x40);
      new Span<byte>((void*)trap, 0x1000).Fill(0xCC);
      IntPtr[] libraries = { LoadLibraryA("ucrtbase.dll"), LoadLibraryA("vcruntime140.dll"), LoadLibraryA("kernel32.dll"), LoadLibraryA("ntdll.dll") };
      uint importRva = BitConverter.ToUInt32(d, exe.PeOffset + 24 + 112 + 8);
      long descriptor = exe.Offset(importRva);
      string Name(long offset)
      {
        int end = (int)offset;
        while (end < d.Length && d[end] != 0) end++;
        return Encoding.ASCII.GetString(d, (int)offset, end - (int)offset);
      }
      for (int n = 0; descriptor > 0; descriptor += 20)
      {
        uint lookupRva = BitConverter.ToUInt32(d, (int)descriptor), nameRva = BitConverter.ToUInt32(d, (int)descriptor + 12);
        uint thunkRva = BitConverter.ToUInt32(d, (int)descriptor + 16);
        if (nameRva == 0) break;
        long lookup = exe.Offset(lookupRva != 0 ? lookupRva : thunkRva);
        for (int k = 0; ; k++, n++)
        {
          ulong entry = BitConverter.ToUInt64(d, (int)lookup + k * 8);
          if (entry == 0) break;
          IntPtr function = IntPtr.Zero;
          if ((entry >> 63) == 0)
          {
            string name = Name(exe.Offset((uint)entry) + 2);
            foreach (var library in libraries)
              if (library != IntPtr.Zero && (function = GetProcAddress(library, name)) != IntPtr.Zero) break;
          }
          if (function == IntPtr.Zero) function = trap + (n % 0x1000);
          *(ulong*)(b + thunkRva + (ulong)k * 8) = (ulong)function;
        }
      }
      s_base = b;
    }
  }
}
