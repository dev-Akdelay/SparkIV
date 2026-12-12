/**********************************************************************\

 RageLib - SparkIV
 GTA VI save games: the two blobs of a save container, their hashes and the
 JSON blocks inside.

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
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace RageLib.GtaVI.Save
{
  /// <summary>
  /// A GTA VI save container's two blobs. "Save Game Header" (0x128 bytes): u32 6, u32 data size, u32 hash of the
  /// data blob, u32 hash of the header's fields, u64 time, u32 build, u32 0x170 + stored size, u32 0x170 + full size,
  /// UTF-16 title. "Save Game Data": a 0x170-byte "ASAV" header (type, flags, sizes, title, a hash of itself at
  /// 0x160), the body and 32 bytes at the end. In a slot save (flag 2) the body is LZ4-compressed, padded to 16 and
  /// encrypted (<see cref="SaveCipher"/>), and the 32 bytes are an authentication code (<see cref="SaveMac"/>); the
  /// body is a "JSAV" document of JSON blocks (<see cref="JsavDocument"/>). Slot saves of older builds have 0 in the
  /// ASAV header's field at 0x10 and keep the LZ4 body unencrypted, without padding or code.
  /// </summary>
  public sealed class SaveGame
  {
    public const int HeaderBlobSize = 0x128;
    public const int DataHeaderSize = 0x170;
    public const int MacSize = 0x20;
    public const string HeaderBlobName = "Save Game Header";
    public const string DataBlobName = "Save Game Data";
    private const uint DataHeaderSeed = 0x4BF672ED;

    public byte[] Header { get; private set; }
    public byte[] Data { get; private set; }

    /// <summary>The body as the game reads it: decrypted and decompressed for a slot save.</summary>
    public byte[] Body { get; private set; }

    /// <summary>The JSON blocks, when the body is a JSAV document (slot saves).</summary>
    public JsavDocument? Document { get; }

    private SaveGame(byte[] header, byte[] data, byte[] body)
    {
      Header = header;
      Data = data;
      Body = body;
      if (body.Length >= 16 && body[0] == 'J' && body[1] == 'S' && body[2] == 'A' && body[3] == 'V')
        Document = JsavDocument.Parse(body);
    }

    public int Type => BitConverter.ToInt32(Data, 8);
    public int Flags => BitConverter.ToInt32(Data, 0xC);
    public bool IsSealed => (Flags & 2) != 0;

    /// <summary>
    /// Whether a sealed body is also encrypted and ends in an authentication code: the ASAV header's field at 0x10
    /// is 0x180 then. Older builds wrote 0 there and stored the LZ4 body as it is, without padding or code.
    /// </summary>
    public bool IsEncrypted => IsSealed && IsEncryptedData(Data);

    private static bool IsEncryptedData(byte[] data) => BitConverter.ToInt32(data, 0x10) != 0;
    public string Title => Utf16(Header, 0x24, 0x100);
    public uint Build => BitConverter.ToUInt32(Header, 0x18);
    public ulong Time => BitConverter.ToUInt64(Header, 0x10);

    /// <summary>
    /// What the load menu shows of a slot save, packed in the header's u32 at 0x18 (the same u32 is at 0x154 of the
    /// ASAV header): bits 8-15 the mission it is named after (UniqueMissionIndex of data/missions.meta), bits 16-24
    /// the completion points (the menu shows points * 100 / <see cref="CompletionPointsTotal"/>, rounded down), bits
    /// 25-31 the story missions passed.
    /// </summary>
    public uint SummaryInfo => Type == 1 ? BitConverter.ToUInt32(Header, 0x18) : 0;

    /// <summary>The mission the load menu names the save after (0 when there is none).</summary>
    public int MissionIndex => (int)((SummaryInfo >> 8) & 0xFF);

    /// <summary>The completion points (9 bits) the load menu's percentage is made of.</summary>
    public int CompletionPoints => (int)((SummaryInfo >> 16) & 0x1FF);

    /// <summary>The story missions passed, as the header has them (7 bits).</summary>
    public int StoryMissionsPassed => (int)(SummaryInfo >> 25);

    /// <summary>
    /// The points that make 100 % in the load menu: between 502 and 505 (the percentages shown for 25 % to 76 % and
    /// three saves fit no other range); 504 is taken.
    /// </summary>
    public const int CompletionPointsTotal = 504;

    /// <summary>The completion the load menu shows, in percent (from the header's points).</summary>
    public float Percent => Type == 1 ? CompletionPoints * 100f / CompletionPointsTotal : 0;

    /// <summary>The completion the game wrote with the save (a float at 0x158 of the ASAV header; the menu does not read it).</summary>
    public float SavedPercent => Type == 1 ? BitConverter.ToSingle(Data, 0x158) : 0;

    /// <summary>
    /// Sets what the load menu shows of a slot save: the mission it is named after, the completion, the story
    /// missions passed and the title (the game shows its own text for the mission; the title is what the save was
    /// written with). Written with the next <see cref="Write"/>, which makes the hashes again.
    /// </summary>
    public void SetSummary(int missionIndex, float percent, string? title, int storyMissionsPassed = -1)
    {
      if (Type != 1) throw new InvalidOperationException("Only slot saves are named after a mission.");
      if (missionIndex < 0 || missionIndex > 255) throw new ArgumentOutOfRangeException(nameof(missionIndex));
      int points = Math.Clamp((int)Math.Ceiling(percent * CompletionPointsTotal / 100f), 0, 0x1FF);
      int passed = storyMissionsPassed < 0 ? StoryMissionsPassed : Math.Clamp(storyMissionsPassed, 0, 0x7F);
      uint info = (SummaryInfo & 0xFF) | ((uint)missionIndex << 8) | ((uint)points << 16) | ((uint)passed << 25);
      BitConverter.TryWriteBytes(Header.AsSpan(0x18), info);
      BitConverter.TryWriteBytes(Data.AsSpan(0x154), info);
      BitConverter.TryWriteBytes(Data.AsSpan(0x158), percent);
      if (title != null)
      {
        byte[] text = new byte[0x100];
        byte[] chars = Encoding.Unicode.GetBytes(title);
        Array.Copy(chars, text, Math.Min(chars.Length, 0xFE) & ~1);
        text.CopyTo(Header, 0x24);
        text.CopyTo(Data, 0x28);
      }
    }

    /// <summary>The container name in the ASAV header (0x128, "SARC0015").</summary>
    public string ContainerName => Encoding.ASCII.GetString(Data, 0x128, 0x20).TrimEnd('\0');

    /// <summary>Sets the container name in the ASAV header, for a copy written into another slot.</summary>
    public void SetContainerName(string name)
    {
      byte[] b = Encoding.ASCII.GetBytes(name);
      if (b.Length >= 0x20) throw new ArgumentException("The container name is too long.", nameof(name));
      Array.Clear(Data, 0x128, 0x20);
      b.CopyTo(Data, 0x128);
    }

    private static string Utf16(byte[] b, int at, int max)
    {
      int end = at;
      while (end + 1 < at + max && end + 1 < b.Length && (b[end] != 0 || b[end + 1] != 0)) end += 2;
      return Encoding.Unicode.GetString(b, at, end - at);
    }

    /// <summary>
    /// Reads a container's blobs. A sealed body needs the executable's <paramref name="cipher"/>; without it the
    /// body stays empty. Throws InvalidDataException for what is no GTA VI save.
    /// </summary>
    public static SaveGame Read(byte[] header, byte[] data, SaveCipher? cipher)
    {
      if (header.Length != HeaderBlobSize || BitConverter.ToUInt32(header, 0) != 6)
        throw new InvalidDataException("The header blob is no GTA VI save header.");
      if (data.Length < DataHeaderSize + MacSize || data[0] != 'A' || data[1] != 'S' || data[2] != 'A' || data[3] != 'V')
        throw new InvalidDataException("The data blob is no GTA VI save (ASAV).");
      int flags = BitConverter.ToInt32(data, 0xC);
      byte[] body;
      if ((flags & 2) != 0 && !IsEncryptedData(data))
      {
        int stored = BitConverter.ToInt32(data, 0x18) - DataHeaderSize;
        int full = BitConverter.ToInt32(data, 0x1C) - DataHeaderSize;
        if (stored <= 0 || stored > data.Length - DataHeaderSize || full <= 0)
          throw new InvalidDataException("The save's sizes do not fit its data.");
        body = Lz4Block.Decompress(data.AsSpan(DataHeaderSize, stored), full);
        if (body.Length != full)
          throw new InvalidDataException("The save's body does not unpack to its size.");
      }
      else if ((flags & 2) != 0)
      {
        if (cipher == null)
        {
          body = Array.Empty<byte>();
        }
        else
        {
          byte[] sealedBody = data.AsSpan(DataHeaderSize, data.Length - DataHeaderSize - MacSize).ToArray();
          cipher.Apply(sealedBody);
          int pad = sealedBody.Length > 0 ? sealedBody[^1] : 0;
          if (pad < 1 || pad > 16 || pad > sealedBody.Length)
            throw new InvalidDataException("The save does not decrypt with this executable (padding " + pad + ").");
          int stored = BitConverter.ToInt32(data, 0x18) - DataHeaderSize;
          int full = BitConverter.ToInt32(data, 0x1C) - DataHeaderSize;
          if (stored != sealedBody.Length - pad)
            throw new InvalidDataException("The save does not decrypt with this executable (size).");
          body = Lz4Block.Decompress(sealedBody.AsSpan(0, stored), full);
          if (body.Length != full)
            throw new InvalidDataException("The save's body does not unpack to its size.");
        }
      }
      else
      {
        body = data.AsSpan(DataHeaderSize, data.Length - DataHeaderSize - MacSize).ToArray();
      }
      return new SaveGame(header, data, body);
    }

    /// <summary>The game's hash: one-at-a-time over signed bytes, mixed at the end, the result seeds the next part.</summary>
    public static uint Hash(ReadOnlySpan<byte> data, uint seed)
    {
      uint h = seed;
      foreach (byte b in data)
      {
        h += unchecked((uint)(sbyte)b);
        h += h << 10;
        h ^= h >> 6;
      }
      h += h << 3;
      h ^= h >> 11;
      h += h << 15;
      return h;
    }

    /// <summary>The header's own hash (+0xC): its time, title, build, sizes and data hash.</summary>
    public static uint HeaderHash(byte[] header)
    {
      uint h = Hash(header.AsSpan(0x10, 8), 0);
      h = Hash(header.AsSpan(0x24, 0x100), h);
      h = Hash(header.AsSpan(0x18, 4), h);
      h = Hash(header.AsSpan(0x1C, 4), h);
      h = Hash(header.AsSpan(0x20, 4), h);
      return Hash(header.AsSpan(0x08, 4), h);
    }

    /// <summary>The ASAV header's hash at 0x160 (over its 0x170 bytes with that field 0).</summary>
    public static uint DataHeaderHash(byte[] data)
    {
      byte[] copy = data.AsSpan(0, DataHeaderSize).ToArray();
      Array.Clear(copy, 0x160, 4);
      return Hash(copy, DataHeaderSeed);
    }

    /// <summary>What the game checks before it reads the body; empty when all is right.</summary>
    public List<string> CheckHashes()
    {
      var problems = new List<string>();
      if (BitConverter.ToUInt32(Header, 4) != Data.Length) problems.Add("data size in the header");
      if (BitConverter.ToUInt32(Header, 8) != Hash(Data, 0)) problems.Add("data hash in the header");
      if (BitConverter.ToUInt32(Header, 0xC) != HeaderHash(Header)) problems.Add("header hash");
      if (BitConverter.ToUInt32(Data, 0x160) != DataHeaderHash(Data)) problems.Add("ASAV header hash");
      return problems;
    }

    /// <summary>
    /// Writes the save again with <see cref="Document"/> (or <see cref="Body"/>) as it is now: packs and encrypts a
    /// sealed body, sets sizes and hashes and lets <paramref name="mac"/> compute the code over the data blob.
    /// Returns the two new blobs; this object keeps the old ones.
    /// </summary>
    public (byte[] header, byte[] data) Write(SaveCipher cipher, Func<byte[], byte[]> mac)
    {
      byte[] body = Document != null ? Document.Build() : Body;
      byte[] dataHeader = Data.AsSpan(0, DataHeaderSize).ToArray();
      byte[] newData;
      if (IsSealed && !IsEncrypted)
      {
        byte[] packed = Lz4Block.Compress(body);
        newData = new byte[DataHeaderSize + packed.Length];
        dataHeader.CopyTo(newData, 0);
        packed.CopyTo(newData, DataHeaderSize);
        BitConverter.TryWriteBytes(newData.AsSpan(0x18), newData.Length);
        BitConverter.TryWriteBytes(newData.AsSpan(0x1C), DataHeaderSize + body.Length);
      }
      else if (IsSealed)
      {
        byte[] packed = Lz4Block.Compress(body);
        int pad = 16 - packed.Length % 16;
        byte[] sealedBody = new byte[packed.Length + pad];
        packed.CopyTo(sealedBody, 0);
        sealedBody.AsSpan(packed.Length).Fill((byte)pad);
        cipher.Apply(sealedBody);
        newData = new byte[DataHeaderSize + sealedBody.Length + MacSize];
        dataHeader.CopyTo(newData, 0);
        sealedBody.CopyTo(newData, DataHeaderSize);
        BitConverter.TryWriteBytes(newData.AsSpan(0x18), DataHeaderSize + packed.Length);
        BitConverter.TryWriteBytes(newData.AsSpan(0x1C), DataHeaderSize + body.Length);
        BitConverter.TryWriteBytes(newData.AsSpan(0x15C), pad);
      }
      else
      {
        newData = new byte[DataHeaderSize + body.Length + MacSize];
        dataHeader.CopyTo(newData, 0);
        body.CopyTo(newData, DataHeaderSize);
        BitConverter.TryWriteBytes(newData.AsSpan(0x1C), newData.Length);
      }
      BitConverter.TryWriteBytes(newData.AsSpan(0x168), newData.Length);
      BitConverter.TryWriteBytes(newData.AsSpan(0x160), 0u);
      BitConverter.TryWriteBytes(newData.AsSpan(0x160), DataHeaderHash(newData));
      if (IsEncrypted)
      {
        byte[] code = mac(newData.AsSpan(0, newData.Length - MacSize).ToArray());
        if (code.Length != MacSize) throw new InvalidOperationException("The authentication code has the wrong size.");
        code.CopyTo(newData, newData.Length - MacSize);
      }

      byte[] header = (byte[])Header.Clone();
      BitConverter.TryWriteBytes(header.AsSpan(4), newData.Length);
      BitConverter.TryWriteBytes(header.AsSpan(0x1C), BitConverter.ToUInt32(newData, 0x18));
      BitConverter.TryWriteBytes(header.AsSpan(0x20), BitConverter.ToUInt32(newData, 0x1C));
      BitConverter.TryWriteBytes(header.AsSpan(8), Hash(newData, 0));
      BitConverter.TryWriteBytes(header.AsSpan(0xC), HeaderHash(header));
      return (header, newData);
    }
  }

  /// <summary>
  /// The body of a slot save: "JSAV", u32 version (3), u32 code block count, u32 script block count, one record per
  /// block {u32 hash, u32 1, u32 0, u32 offset, u32 length}, then (16-aligned) the JSON text
  /// {"CodeSaveBlocks":[...],"ScriptSaveBlocks":[...]} whose blocks the records point at; NULs to a multiple of 16.
  /// Keys are "$0x" + the joaat of a name.
  /// </summary>
  public sealed class JsavDocument
  {
    public int Version { get; private set; }
    public List<JsavBlock> Blocks { get; } = new List<JsavBlock>();

    public static JsavDocument Parse(byte[] body)
    {
      var doc = new JsavDocument { Version = BitConverter.ToInt32(body, 4) };
      int code = BitConverter.ToInt32(body, 8), script = BitConverter.ToInt32(body, 12);
      if (code < 0 || script < 0 || 16 + (code + script) * 20 > body.Length)
        throw new InvalidDataException("The save's block table is broken.");
      for (int i = 0; i < code + script; i++)
      {
        int at = 16 + i * 20;
        uint hash = BitConverter.ToUInt32(body, at);
        int offset = BitConverter.ToInt32(body, at + 12), length = BitConverter.ToInt32(body, at + 16);
        if (offset < 0 || length < 0 || offset + length > body.Length) throw new InvalidDataException("A save block lies outside the body.");
        doc.Blocks.Add(new JsavBlock(hash, i >= code, Encoding.UTF8.GetString(body, offset, length)));
      }
      return doc;
    }

    public byte[] Build()
    {
      int n = Blocks.Count;
      int codeCount = 0;
      foreach (var b in Blocks) if (!b.IsScript) codeCount++;
      int head = 16 + n * 20;
      int jsonStart = (head + 15) & ~15;
      var text = new MemoryStream();
      void Put(string s) { var b = Encoding.UTF8.GetBytes(s); text.Write(b, 0, b.Length); }
      var places = new (int offset, int length)[n];
      Put("{\"CodeSaveBlocks\":[\r\n");
      for (int i = 0; i < n; i++)
      {
        if (i == codeCount) Put("],\r\n\"ScriptSaveBlocks\":[\r\n");
        else if (i > 0) Put(",\r\n");
        byte[] block = Encoding.UTF8.GetBytes(Blocks[i].Text);
        places[i] = (jsonStart + (int)text.Length, block.Length);
        text.Write(block, 0, block.Length);
      }
      Put("]\r\n}");
      int total = jsonStart + (int)text.Length;
      int padded = (total + 1 + 15) & ~15; // at least one NUL
      var output = new byte[padded];
      Encoding.ASCII.GetBytes("JSAV").CopyTo(output, 0);
      BitConverter.TryWriteBytes(output.AsSpan(4), Version);
      BitConverter.TryWriteBytes(output.AsSpan(8), codeCount);
      BitConverter.TryWriteBytes(output.AsSpan(12), n - codeCount);
      for (int i = 0; i < n; i++)
      {
        int at = 16 + i * 20;
        BitConverter.TryWriteBytes(output.AsSpan(at), Blocks[i].Hash);
        BitConverter.TryWriteBytes(output.AsSpan(at + 4), 1);
        BitConverter.TryWriteBytes(output.AsSpan(at + 12), places[i].offset);
        BitConverter.TryWriteBytes(output.AsSpan(at + 16), places[i].length);
      }
      text.ToArray().CopyTo(output, jsonStart);
      return output;
    }
  }

  /// <summary>One save block: its JSON text as stored, parsed when needed; written again only when changed.</summary>
  public sealed class JsavBlock
  {
    private JsavNode? _root;
    private readonly string _text;

    public JsavBlock(uint hash, bool isScript, string text)
    {
      Hash = hash;
      IsScript = isScript;
      _text = text;
    }

    public uint Hash { get; }
    public bool IsScript { get; }
    public bool Changed { get; private set; }

    public JsavNode Root => _root ??= JsavNode.Parse(_text);

    /// <summary>The block as the game writes it: compact, numbers as read, new floats with six decimals.</summary>
    public string Text => Changed && _root != null ? _root.ToJson() : _text;

    /// <summary>Marks the block changed after an edit of <see cref="Root"/>.</summary>
    public void MarkChanged() => Changed = true;

    /// <summary>The block's name key (the one key inside the outer wrapper) as a hash, or 0.</summary>
    public uint NameHash
    {
      get
      {
        if (Root.Kind == JsavKind.Object && Root.Members.Count == 1)
        {
          var inner = Root.Members[0].Value;
          if (inner.Kind == JsavKind.Object && inner.Members.Count > 0) return JsavNode.KeyHash(inner.Members[0].Key);
        }
        return 0;
      }
    }
  }

  public enum JsavKind { Object, Array, String, Number, True, False, Null }

  /// <summary>
  /// A JSON value of a save block. Objects keep their members in order and may hold a key more than once (the game
  /// writes such objects), which System.Text.Json's mutable nodes do not allow.
  /// </summary>
  public sealed class JsavNode
  {
    public JsavKind Kind { get; set; }

    /// <summary>An object's members, in order (keys may repeat).</summary>
    public List<KeyValuePair<string, JsavNode>> Members { get; } = new List<KeyValuePair<string, JsavNode>>();

    /// <summary>An array's items.</summary>
    public List<JsavNode> Items { get; } = new List<JsavNode>();

    /// <summary>A string's text, or a number as written ("930.047974").</summary>
    public string Value { get; set; } = "";

    public static JsavNode NewObject(params (string key, JsavNode value)[] members)
    {
      var n = new JsavNode { Kind = JsavKind.Object };
      foreach (var (key, value) in members) n.Members.Add(new KeyValuePair<string, JsavNode>(key, value));
      return n;
    }

    public static JsavNode NewInteger(long value) => new JsavNode { Kind = JsavKind.Number, Value = value.ToString(CultureInfo.InvariantCulture) };

    public static JsavNode NewString(string value) => new JsavNode { Kind = JsavKind.String, Value = value };

    /// <summary>A hashed name as the game stores it: {"$data": "0x1234abcd"}.</summary>
    public static JsavNode NewHash(uint hash) => NewObject(("$data", NewString("0x" + hash.ToString("x8", CultureInfo.InvariantCulture))));

    /// <summary>The key of a hash as the game writes it ("$0x1234abcd").</summary>
    public static string Key(uint hash) => "$0x" + hash.ToString("x8", CultureInfo.InvariantCulture);

    public static JsavNode Parse(string json)
    {
      using var doc = JsonDocument.Parse(json);
      return From(doc.RootElement);
    }

    private static JsavNode From(JsonElement e)
    {
      var n = new JsavNode();
      switch (e.ValueKind)
      {
        case JsonValueKind.Object:
          n.Kind = JsavKind.Object;
          foreach (var p in e.EnumerateObject()) n.Members.Add(new KeyValuePair<string, JsavNode>(p.Name, From(p.Value)));
          break;
        case JsonValueKind.Array:
          n.Kind = JsavKind.Array;
          foreach (var x in e.EnumerateArray()) n.Items.Add(From(x));
          break;
        case JsonValueKind.String:
          n.Kind = JsavKind.String;
          n.Value = e.GetString() ?? "";
          break;
        case JsonValueKind.Number:
          n.Kind = JsavKind.Number;
          n.Value = e.GetRawText();
          break;
        case JsonValueKind.True: n.Kind = JsavKind.True; break;
        case JsonValueKind.False: n.Kind = JsavKind.False; break;
        default: n.Kind = JsavKind.Null; break;
      }
      return n;
    }

    /// <summary>The first member named <paramref name="key"/>, or null.</summary>
    public JsavNode? this[string key]
    {
      get
      {
        foreach (var kv in Members) if (kv.Key == key) return kv.Value;
        return null;
      }
    }

    /// <summary>The first member whose key is the hash <paramref name="hash"/> ("$0x..."), or null.</summary>
    public JsavNode? Get(uint hash) => this["$0x" + hash.ToString("x8", CultureInfo.InvariantCulture)];

    /// <summary>The hash of a "$0x1234abcd" key, or 0.</summary>
    public static uint KeyHash(string key) =>
      key.StartsWith("$0x", StringComparison.Ordinal) && uint.TryParse(key.AsSpan(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint h) ? h : 0;

    /// <summary>Whether this is a hashed name as the game stores it: {"$data": "0x1234abcd"}.</summary>
    public bool IsHash(out uint hash)
    {
      hash = 0;
      if (Kind != JsavKind.Object || Members.Count != 1 || Members[0].Key != "$data") return false;
      var v = Members[0].Value;
      return v.Kind == JsavKind.String && v.Value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
             uint.TryParse(v.Value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hash);
    }

    public bool IsFloat => Kind == JsavKind.Number && Value.IndexOfAny(new[] { '.', 'e', 'E' }) >= 0;

    public void SetBool(bool value) { Kind = value ? JsavKind.True : JsavKind.False; Value = ""; }
    public void SetInteger(long value) { Kind = JsavKind.Number; Value = value.ToString(CultureInfo.InvariantCulture); }
    public void SetFloat(double value) { Kind = JsavKind.Number; Value = value.ToString("F6", CultureInfo.InvariantCulture); }
    public void SetString(string value) { Kind = JsavKind.String; Value = value; }
    public void SetHash(uint hash) => Members[0].Value.SetString("0x" + hash.ToString("x8", CultureInfo.InvariantCulture));

    public string ToJson()
    {
      var sb = new StringBuilder();
      Append(sb);
      return sb.ToString();
    }

    private void Append(StringBuilder sb)
    {
      switch (Kind)
      {
        case JsavKind.Object:
          sb.Append('{');
          for (int i = 0; i < Members.Count; i++)
          {
            if (i > 0) sb.Append(',');
            AppendString(sb, Members[i].Key);
            sb.Append(':');
            Members[i].Value.Append(sb);
          }
          sb.Append('}');
          break;
        case JsavKind.Array:
          sb.Append('[');
          for (int i = 0; i < Items.Count; i++)
          {
            if (i > 0) sb.Append(',');
            Items[i].Append(sb);
          }
          sb.Append(']');
          break;
        case JsavKind.String: AppendString(sb, Value); break;
        case JsavKind.Number: sb.Append(Value); break;
        case JsavKind.True: sb.Append("true"); break;
        case JsavKind.False: sb.Append("false"); break;
        default: sb.Append("null"); break;
      }
    }

    private static void AppendString(StringBuilder sb, string s)
    {
      sb.Append('"');
      foreach (char c in s)
      {
        switch (c)
        {
          case '"': sb.Append("\\\""); break;
          case '\\': sb.Append("\\\\"); break;
          case '\n': sb.Append("\\n"); break;
          case '\r': sb.Append("\\r"); break;
          case '\t': sb.Append("\\t"); break;
          default:
            if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            else sb.Append(c);
            break;
        }
      }
      sb.Append('"');
    }
  }
}