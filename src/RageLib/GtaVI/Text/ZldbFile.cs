/**********************************************************************\

 RageLib
 Copyright (C) 2026  reditec

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU General Public License as published by
 the Free Software Foundation, either version 3 of the License, or
 (at your option) any later version.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU General Public License for more details.

 You should have received a copy of the GNU General Public License
 along with this program.  If not, see <http://www.gnu.org/licenses/>.

\**********************************************************************/

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RageLib.GtaVI.Pc;

namespace RageLib.GtaVI.Text
{
  /// <summary>One text of a GTA VI text database: the 32-bit key of its label and the text.</summary>
  public readonly struct ZldbEntry
  {
    public ZldbEntry(uint key, string text) { Key = key; Text = text; }
    public uint Key { get; }
    public string Text { get; }
  }

  /// <summary>
  /// A GTA VI text database (.zldbmt, e.g. data\lang\american_final.rpf\global.zldbmt): the game's texts -
  /// subtitles, objectives, menus, item descriptions - by the 32-bit key of their label.
  /// </summary>
  /// <remarks>
  /// A resource (system section only). Its root holds, at 0x38, a pointer to a list of blocks and, at 0x4C,
  /// how many there are; a block is (u32 kind, u32 bytes, u64 pointer). The kinds:
  /// <list type="bullet">
  /// <item>0x0101: the keys, a hash table in groups of 0x110 bytes - 16 control bytes (0x80 for an empty
  /// slot, else the key's low 7 bits), then 16 slots of (u32 key, u32 0, u64 value); the text's number is
  /// value &gt;&gt; 24.</item>
  /// <item>0xA8478889: per text, 16 bytes ending in a u64 that names where it starts: (value &amp; 0xFF) - 4
  /// is the page, value &gt;&gt; 20 the offset in it.</item>
  /// <item>0x10: a page of the strings (UTF-8, each ending in a zero byte), up to 1 MB each, in order.</item>
  /// </list>
  /// The keys are not plain hashes of the labels (many have runs of zero bits); what makes them is not known,
  /// so they are shown as numbers.
  /// </remarks>
  public sealed class ZldbFile
  {
    private const uint KeysBlock = 0x0101, OffsetsBlock = 0xA8478889, PageBlock = 0x10;
    private const int GroupBytes = 0x110;

    public IReadOnlyList<ZldbEntry> Entries { get; private set; } = Array.Empty<ZldbEntry>();

    /// <summary>Reads a text database from SparkIV's resource container (or from its bare system bytes).</summary>
    public static ZldbFile Open(byte[] data)
    {
      ReadOnlySpan<byte> sys = data;
      if (Rpf9Resource.TryOpen(data, out _, out var system, out _))
      {
        sys = system.Span;
      }
      if (sys.Length < 0x50)
      {
        throw new InvalidDataException("Too short to be a GTA VI text database.");
      }

      int length = sys.Length;
      int At(ulong pointer)
      {
        long at = (long)(pointer - Rpf9Resource.SystemBase);
        if (pointer < Rpf9Resource.SystemBase || at >= length)
        {
          throw new InvalidDataException($"Not a GTA VI text database: pointer 0x{pointer:X} lies outside it.");
        }
        return (int)at;
      }

      int list = At(BinaryPrimitives.ReadUInt64LittleEndian(sys.Slice(0x38)));
      int count = BinaryPrimitives.ReadUInt16LittleEndian(sys.Slice(0x4C));
      (int at, int bytes) keys = (-1, 0), offsets = (-1, 0);
      var pages = new List<(int at, int bytes)>();
      for (int i = 0; i < count; i++)
      {
        var block = sys.Slice(list + i * 16, 16);
        uint kind = BinaryPrimitives.ReadUInt32LittleEndian(block);
        int bytes = (int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(4));
        int at = At(BinaryPrimitives.ReadUInt64LittleEndian(block.Slice(8)));
        if (at + (long)bytes > sys.Length)
        {
          throw new InvalidDataException("Not a GTA VI text database: a block runs past its end.");
        }
        if (kind == KeysBlock) keys = (at, bytes);
        else if (kind == OffsetsBlock) offsets = (at, bytes);
        else if (kind == PageBlock) pages.Add((at, bytes));
      }
      if (keys.at < 0 || offsets.at < 0 || pages.Count == 0)
      {
        throw new InvalidDataException("Not a GTA VI text database: its key table, offsets or strings are missing.");
      }

      // Each text, by its number.
      int texts = offsets.bytes / 16;
      var strings = new string[texts];
      for (int i = 0; i < texts; i++)
      {
        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(sys.Slice(offsets.at + i * 16 + 8));
        int page = (int)(value & 0xFF) - 4;
        long offset = (long)(value >> 20);
        if (page < 0 || page >= pages.Count || offset >= pages[page].bytes)
        {
          strings[i] = "";
          continue;
        }
        var bytes = sys.Slice(pages[page].at + (int)offset, pages[page].bytes - (int)offset);
        int end = bytes.IndexOf((byte)0);
        strings[i] = Encoding.UTF8.GetString(end < 0 ? bytes : bytes.Slice(0, end));
      }

      // The keys, in the order of their texts.
      var entries = new List<(int index, uint key)>();
      for (int g = 0; g + GroupBytes <= keys.bytes; g += GroupBytes)
      {
        var group = sys.Slice(keys.at + g, GroupBytes);
        for (int k = 0; k < 16; k++)
        {
          if (group[k] == 0x80)
          {
            continue;
          }
          var slot = group.Slice(16 + k * 16, 16);
          uint key = BinaryPrimitives.ReadUInt32LittleEndian(slot);
          long index = (long)(BinaryPrimitives.ReadUInt64LittleEndian(slot.Slice(8)) >> 24);
          if (index < texts)
          {
            entries.Add(((int)index, key));
          }
        }
      }
      entries.Sort((a, b) => a.index.CompareTo(b.index));
      var result = new ZldbEntry[entries.Count];
      for (int i = 0; i < entries.Count; i++)
      {
        result[i] = new ZldbEntry(entries[i].key, strings[entries[i].index]);
      }
      return new ZldbFile { Entries = result };
    }
  }
}
