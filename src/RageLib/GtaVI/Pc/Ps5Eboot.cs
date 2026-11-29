/**********************************************************************\

 RageLib - SparkIV
 The GTA VI PlayStation 5 executable (eboot.bin): a decrypted SELF.

 Layout: SELF header (magic 4F 15 3D 1D), at 0x18 the u16 segment count, at 0x20 the segment table (32 bytes each:
 u64 flags, u64 file offset, u64 stored size, u64 size), then the ELF header and its program headers. A segment with
 flag 0x800 holds the data of program header (flags >> 20) & 0xFFF; in this dump stored size == size (plain).
 The executable is position independent: pointers in its data are 0 in the file and are set at load time by
 R_X86_64_RELATIVE relocations (target = addend), listed by the dynamic table (DT_RELA / DT_RELASZ).
 Used to read the RPF9 member-payload key blobs, which a descriptor array points to (tools/re/ps5/ps5_elf.py).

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

namespace RageLib.GtaVI.Pc
{
  /// <summary>Address mapping and pointer relocations of a decrypted PS5 SELF (eboot.bin).</summary>
  internal sealed class Ps5Eboot
  {
    private readonly byte[] _b;
    private readonly List<(ulong vaddr, long size, long file)> _segments = new List<(ulong, long, long)>();
    private readonly List<(uint type, ulong vaddr, ulong filesz)> _ph = new List<(uint, ulong, ulong)>();

    private Ps5Eboot(byte[] b) { _b = b; }

    /// <summary>Whether <paramref name="b"/> is a SELF (magic 4F 15 3D 1D).</summary>
    public static bool IsSelf(byte[] b) => b.Length > 0x40 && BinaryPrimitives.ReadUInt32LittleEndian(b) == 0x1D3D154F;

    /// <summary>Parses the SELF, or returns null if it is not one with a plain ELF inside.</summary>
    public static Ps5Eboot Open(byte[] b)
    {
      if (!IsSelf(b)) return null;
      var e = new Ps5Eboot(b);
      int nseg = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(0x18));
      int elf = b.AsSpan(0x20 + 32 * nseg, Math.Min(0x1000, b.Length - (0x20 + 32 * nseg))).IndexOf("\u007fELF"u8);
      if (elf < 0) return null;
      elf += 0x20 + 32 * nseg;
      long phoff = (long)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(elf + 32));
      int phent = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(elf + 54));
      int phnum = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(elf + 56));
      for (int i = 0; i < phnum; i++)
      {
        int p = elf + (int)phoff + i * phent;
        e._ph.Add((BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(p)),
                   BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(p + 16)),
                   BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(p + 32))));
      }
      for (int k = 0; k < nseg; k++)
      {
        int s = 0x20 + 32 * k;
        ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(s));
        long off = (long)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(s + 8));
        long stored = (long)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(s + 16));
        long size = (long)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(s + 24));
        int ph = (int)((flags >> 20) & 0xFFF);
        if ((flags & 0x800) == 0 || stored != size || ph >= e._ph.Count) continue;
        e._segments.Add((e._ph[ph].vaddr, size, off));
      }
      return e;
    }

    /// <summary>The code segment (the one loaded at virtual address 0): its file offset and size, or (0, 0).</summary>
    public (long File, long Size) CodeSegment
    {
      get
      {
        foreach (var (va, size, file) in _segments)
          if (va == 0) return (file, size);
        return (0, 0);
      }
    }

    /// <summary>The file offset of a virtual address, or -1.</summary>
    public long FileOffset(ulong vaddr)
    {
      foreach (var (va, size, file) in _segments)
        if (vaddr >= va && vaddr < va + (ulong)size) return file + (long)(vaddr - va);
      return -1;
    }

    /// <summary>The virtual address of a file offset, or null.</summary>
    public ulong? VirtualAddress(long file)
    {
      foreach (var (va, size, f) in _segments)
        if (file >= f && file < f + size) return va + (ulong)(file - f);
      return null;
    }

    /// <summary>
    /// The targets of the R_X86_64_RELATIVE relocations at the given pointer addresses (vaddr of the pointer ->
    /// vaddr it is set to). Addresses without one are left out.
    /// </summary>
    public Dictionary<ulong, ulong> RelocationTargets(ICollection<ulong> pointers)
    {
      var result = new Dictionary<ulong, ulong>();
      int dyn = _ph.FindIndex(p => p.type == 2);   // PT_DYNAMIC
      if (dyn < 0) return result;
      long d = FileOffset(_ph[dyn].vaddr);
      if (d < 0) return result;
      ulong rela = 0, relasz = 0;
      for (long o = d; o + 16 <= d + (long)_ph[dyn].filesz; o += 16)
      {
        long tag = BinaryPrimitives.ReadInt64LittleEndian(_b.AsSpan((int)o));
        ulong val = BinaryPrimitives.ReadUInt64LittleEndian(_b.AsSpan((int)o + 8));
        if (tag == 0) break;
        if ((tag == 7 || tag == 0x6100002F) && rela == 0) rela = val;      // DT_RELA / DT_SCE_RELA
        if ((tag == 8 || tag == 0x61000031) && relasz == 0) relasz = val;  // DT_RELASZ / DT_SCE_RELASZ
      }
      long r = rela == 0 ? -1 : FileOffset(rela);
      if (r < 0 || relasz == 0) return result;
      var want = new HashSet<ulong>(pointers);
      for (long o = r; o + 24 <= r + (long)relasz && o + 24 <= _b.Length; o += 24)
      {
        ulong at = BinaryPrimitives.ReadUInt64LittleEndian(_b.AsSpan((int)o));
        if (!want.Contains(at)) continue;
        ulong info = BinaryPrimitives.ReadUInt64LittleEndian(_b.AsSpan((int)o + 8));
        if ((info & 0xFFFFFFFF) == 8)   // R_X86_64_RELATIVE
          result[at] = (ulong)BinaryPrimitives.ReadInt64LittleEndian(_b.AsSpan((int)o + 16));
      }
      return result;
    }
  }
}
