/**********************************************************************\

 RageLib - SparkIV
 The parts of the GTA VI executable a save game is read and written with.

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
using System.Collections.Generic;
using System.IO;

namespace RageLib.GtaVI.Save
{
  /// <summary>
  /// The Xbox Series executable (game_scarlett_master.exe) as a PE image: sections, address mapping and searches in
  /// its code. Nothing of it is stored by SparkIV; every table and key is found in the user's own file.
  /// </summary>
  public sealed class SaveExecutable
  {
    public sealed class Section
    {
      public string Name = "";
      public uint Rva, VirtualSize, Raw, RawSize, Flags;
      public bool IsCode => (Flags & 0x20000000) != 0; // IMAGE_SCN_MEM_EXECUTE
    }

    public byte[] Data { get; }
    public ulong ImageBase { get; }
    public uint SizeOfImage { get; }
    public uint SizeOfHeaders { get; }
    public int PeOffset { get; }
    public IReadOnlyList<Section> Sections { get; }

    private SaveExecutable(byte[] data, ulong imageBase, uint sizeOfImage, uint sizeOfHeaders, int pe, List<Section> sections)
    {
      Data = data;
      ImageBase = imageBase;
      SizeOfImage = sizeOfImage;
      SizeOfHeaders = sizeOfHeaders;
      PeOffset = pe;
      Sections = sections;
    }

    /// <summary>Reads a PE32+ image; throws InvalidDataException for anything else (the PS5 eboot.bin has no saves here).</summary>
    public static SaveExecutable Open(byte[] data)
    {
      if (data.Length < 0x400 || data[0] != 'M' || data[1] != 'Z')
        throw new InvalidDataException("Not a Windows/Xbox executable.");
      int pe = BitConverter.ToInt32(data, 0x3C);
      if (pe <= 0 || pe + 0x108 > data.Length || BitConverter.ToUInt32(data, pe) != 0x00004550)
        throw new InvalidDataException("Not a PE executable.");
      int sections = BitConverter.ToUInt16(data, pe + 6);
      int optSize = BitConverter.ToUInt16(data, pe + 20);
      if (BitConverter.ToUInt16(data, pe + 24) != 0x20B)
        throw new InvalidDataException("Not a 64-bit executable.");
      ulong imageBase = BitConverter.ToUInt64(data, pe + 24 + 24);
      uint sizeOfImage = BitConverter.ToUInt32(data, pe + 24 + 56);
      uint sizeOfHeaders = BitConverter.ToUInt32(data, pe + 24 + 60);
      var list = new List<Section>();
      for (int i = 0; i < sections; i++)
      {
        int o = pe + 24 + optSize + i * 40;
        string name = System.Text.Encoding.ASCII.GetString(data, o, 8).TrimEnd('\0');
        list.Add(new Section
        {
          Name = name,
          VirtualSize = BitConverter.ToUInt32(data, o + 8),
          Rva = BitConverter.ToUInt32(data, o + 12),
          RawSize = BitConverter.ToUInt32(data, o + 16),
          Raw = BitConverter.ToUInt32(data, o + 20),
          Flags = BitConverter.ToUInt32(data, o + 36),
        });
      }
      return new SaveExecutable(data, imageBase, sizeOfImage, sizeOfHeaders, pe, list);
    }

    /// <summary>File offset of an RVA, or -1.</summary>
    public long Offset(ulong rva)
    {
      foreach (var s in Sections)
      {
        uint size = Math.Max(s.VirtualSize, s.RawSize);
        if (rva >= s.Rva && rva < (ulong)s.Rva + size)
        {
          ulong off = rva - s.Rva;
          return off < s.RawSize ? (long)(s.Raw + off) : -1;
        }
      }
      return -1;
    }

    /// <summary>RVA of a file offset, or -1.</summary>
    public long Rva(long offset)
    {
      foreach (var s in Sections)
        if (offset >= s.Raw && offset < (long)s.Raw + s.RawSize)
          return s.Rva + (offset - s.Raw);
      return -1;
    }

    /// <summary>File offset of a virtual address (a pointer in the image), or -1.</summary>
    public long OffsetOfVa(ulong va) => va < ImageBase ? -1 : Offset(va - ImageBase);

    public byte[]? Read(ulong rva, int length)
    {
      long o = Offset(rva);
      if (o < 0 || o + length > Data.Length) return null;
      var b = new byte[length];
      Array.Copy(Data, o, b, 0, length);
      return b;
    }

    /// <summary>File offsets of <paramref name="pattern"/> in the code sections.</summary>
    public IEnumerable<long> FindInCode(byte[] pattern)
    {
      foreach (var s in Sections)
      {
        if (!s.IsCode) continue;
        int start = (int)s.Raw, end = (int)Math.Min(Data.Length, (long)s.Raw + s.RawSize);
        int at = start;
        while (at < end)
        {
          int i = Data.AsSpan(at, end - at).IndexOf(pattern);
          if (i < 0) break;
          yield return at + i;
          at += i + 1;
        }
      }
    }

    /// <summary>File offsets of <paramref name="pattern"/> anywhere in the file.</summary>
    public IEnumerable<long> FindAnywhere(byte[] pattern)
    {
      int at = 0;
      while (at < Data.Length)
      {
        int i = Data.AsSpan(at).IndexOf(pattern);
        if (i < 0) yield break;
        yield return at + i;
        at += i + 1;
      }
    }

    /// <summary>Target RVA of the rel32 that starts at file offset <paramref name="relAt"/> (instruction ends at relAt + 4 + extra).</summary>
    public long RelTarget(long relAt, int extra = 0)
    {
      long rva = Rva(relAt);
      if (rva < 0) return -1;
      return rva + 4 + extra + BitConverter.ToInt32(Data, (int)relAt);
    }

    /// <summary>
    /// The key-descriptor records of the game's key table: {u32 tag, u32 id, u64 pointer, u64 size}; the file
    /// offset of the key's bytes for the record with <paramref name="tag"/>, <paramref name="id"/> and
    /// <paramref name="size"/>, or -1.
    /// </summary>
    public long FindKey(uint tag, uint id, ulong size)
    {
      var pattern = new byte[8];
      BitConverter.TryWriteBytes(pattern.AsSpan(0, 4), tag);
      BitConverter.TryWriteBytes(pattern.AsSpan(4, 4), id);
      foreach (long o in FindAnywhere(pattern))
      {
        if (o % 8 != 0 || o + 24 > Data.Length) continue;
        if (BitConverter.ToUInt64(Data, (int)o + 16) != size) continue;
        long target = OffsetOfVa(BitConverter.ToUInt64(Data, (int)o + 8));
        if (target >= 0 && target + (long)size <= Data.Length) return target;
      }
      return -1;
    }

    /// <summary>The start of the function holding file offset <paramref name="at"/> (after the int3 padding before it).</summary>
    public long FunctionStart(long at, int maxBack = 0x4000)
    {
      for (long o = at; o > at - maxBack && o > 2; o--)
        if (Data[o - 1] == 0xCC && Data[o - 2] == 0xCC) return o;
      return -1;
    }
  }
}
