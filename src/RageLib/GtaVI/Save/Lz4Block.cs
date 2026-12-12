/**********************************************************************\

 RageLib - SparkIV
 LZ4 block format (no frame): the compression of GTA VI save games.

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

namespace RageLib.GtaVI.Save
{
  /// <summary>
  /// The LZ4 block format: sequences of a token (literal length, match length), literals, a 16-bit offset back and
  /// the match. No frame, no checksum: the save's header gives the sizes.
  /// </summary>
  public static class Lz4Block
  {
    /// <summary>Decompresses a whole block; throws on a broken stream.</summary>
    public static byte[] Decompress(ReadOnlySpan<byte> src, int sizeHint = 0)
    {
      byte[] buf = Array.Empty<byte>();
      int n = 0; // bytes in buf
      void Ensure(int more)
      {
        if (n + more <= buf.Length) return;
        int size = Math.Max(buf.Length * 2, Math.Max(n + more, sizeHint > 0 ? sizeHint : 1 << 16));
        Array.Resize(ref buf, size);
      }
      int i = 0;
      while (i < src.Length)
      {
        int token = src[i++];
        int literals = token >> 4;
        if (literals == 15)
        {
          int b;
          do
          {
            if (i >= src.Length) throw new InvalidDataException("LZ4: literal length runs past the end");
            b = src[i++];
            literals += b;
          } while (b == 255);
        }
        if (i + literals > src.Length) throw new InvalidDataException("LZ4: literals run past the end");
        Ensure(literals);
        src.Slice(i, literals).CopyTo(buf.AsSpan(n));
        n += literals;
        i += literals;
        if (i >= src.Length) break; // the last sequence has literals only
        if (i + 2 > src.Length) throw new InvalidDataException("LZ4: offset runs past the end");
        int offset = src[i] | (src[i + 1] << 8);
        i += 2;
        if (offset == 0 || offset > n) throw new InvalidDataException("LZ4: offset " + offset + " outside the output");
        int match = token & 15;
        if (match == 15)
        {
          int b;
          do
          {
            if (i >= src.Length) throw new InvalidDataException("LZ4: match length runs past the end");
            b = src[i++];
            match += b;
          } while (b == 255);
        }
        match += 4;
        Ensure(match);
        int from = n - offset;
        if (offset >= match)
        {
          Buffer.BlockCopy(buf, from, buf, n, match);
          n += match;
        }
        else
        {
          for (int k = 0; k < match; k++) buf[n++] = buf[from + k];
        }
      }
      Array.Resize(ref buf, n);
      return buf;
    }

    /// <summary>Compresses into one block (greedy, one hash table of the last position of each 4-byte run).</summary>
    public static byte[] Compress(ReadOnlySpan<byte> src)
    {
      const int MinMatch = 4, LastLiterals = 5, MfLimit = 12, HashBits = 16;
      var output = new MemoryStream(src.Length / 2 + 64);
      int[] table = new int[1 << HashBits];
      Array.Fill(table, -1);
      int n = src.Length;
      int anchor = 0, i = 0;
      int limit = n - MfLimit;

      static int Hash(uint v) => (int)((v * 2654435761u) >> (32 - HashBits));
      void WriteLength(int value)
      {
        while (value >= 255) { output.WriteByte(255); value -= 255; }
        output.WriteByte((byte)value);
      }
      void Emit(ReadOnlySpan<byte> s, int litStart, int litEnd, int offset, int matchLength)
      {
        int literals = litEnd - litStart;
        int ml = matchLength > 0 ? matchLength - MinMatch : 0;
        int token = (Math.Min(literals, 15) << 4) | (matchLength > 0 ? Math.Min(ml, 15) : 0);
        output.WriteByte((byte)token);
        if (literals >= 15) WriteLength(literals - 15);
        output.Write(s.Slice(litStart, literals));
        if (matchLength > 0)
        {
          output.WriteByte((byte)offset);
          output.WriteByte((byte)(offset >> 8));
          if (ml >= 15) WriteLength(ml - 15);
        }
      }

      while (i < limit)
      {
        uint v = BitConverter.ToUInt32(src.Slice(i, 4));
        int h = Hash(v);
        int candidate = table[h];
        table[h] = i;
        if (candidate >= 0 && i - candidate <= 0xFFFF && BitConverter.ToUInt32(src.Slice(candidate, 4)) == v)
        {
          int length = MinMatch;
          int max = n - LastLiterals - i;
          while (length < max && src[candidate + length] == src[i + length]) length++;
          Emit(src, anchor, i, i - candidate, length);
          int end = Math.Min(i + length, limit);
          for (int k = i + 1; k < end; k++) table[Hash(BitConverter.ToUInt32(src.Slice(k, 4)))] = k;
          i += length;
          anchor = i;
        }
        else
        {
          i++;
        }
      }
      Emit(src, anchor, n, 0, 0);
      return output.ToArray();
    }
  }
}
