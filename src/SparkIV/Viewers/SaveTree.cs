/**********************************************************************\

 SparkIV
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
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RageLib.GtaVI.Save;
using RageLib.GtaVI.Scripting;

namespace SparkIV.WinUI
{
  public enum SaveValueKind { Object, Array, Bool, Integer, Float, Text, Hash, Null }

  /// <summary>Names of save keys and hashed values from SparkIV's name lists.</summary>
  internal static class SaveNames
  {
    /// <summary>The name of a hash (keys are hashed as written, values usually lower case), or null.</summary>
    public static string? Find(uint hash) => ScriptTypesVI.LookupName(hash) ?? ScriptTypesVI.LookupHashString(hash);

    public static string Show(uint hash) => Find(hash) ?? "0x" + hash.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>A key as shown: its name, else the hash.</summary>
    public static string Key(string key)
    {
      uint h = JsavNode.KeyHash(key);
      return h != 0 ? Show(h) : key;
    }

    /// <summary>joaat of the lower-case text, as the game hashes the names it stores as values.</summary>
    public static uint Joaat(string text)
    {
      uint h = 0;
      foreach (byte b in Encoding.UTF8.GetBytes(text.ToLowerInvariant()))
      {
        h += b;
        h += h << 10;
        h ^= h >> 6;
      }
      h += h << 3;
      h ^= h >> 11;
      h += h << 15;
      return h;
    }
  }

  /// <summary>One node of a save block in the tree: a block, a group, a list or a value.</summary>
  public sealed class SaveTreeItem
  {
    private readonly JsavBlock _block;
    private readonly JsavNode _node;
    private readonly string? _key;
    private readonly int _index;
    private readonly string _path;
    private readonly bool _isBlock;

    private SaveTreeItem(JsavBlock block, JsavNode node, string? key, int index, string path, bool isBlock)
    {
      _block = block;
      _node = node;
      _key = key;
      _index = index;
      _path = path;
      _isBlock = isBlock;
    }

    /// <summary>A block, shown from its named content (the wrappers around it skipped).</summary>
    public static SaveTreeItem ForBlock(JsavBlock block)
    {
      string name = SaveNames.Show(block.NameHash);
      // code blocks: {"$wrapper": {"$name": {...}}}; script blocks: {"$wrapper": {"$name": {"$data-wrapper": {...}}}}
      JsavNode content = block.Root;
      for (int depth = 0; depth < (block.IsScript ? 3 : 2) && content.Kind == JsavKind.Object && content.Members.Count == 1; depth++)
        content = content.Members[0].Value;
      return new SaveTreeItem(block, content, null, -1, (block.IsScript ? "Script" : "Code") + " / " + name, true);
    }

    public SaveValueKind Kind
    {
      get
      {
        if (_node.IsHash(out _)) return SaveValueKind.Hash;
        return _node.Kind switch
        {
          JsavKind.Object => SaveValueKind.Object,
          JsavKind.Array => SaveValueKind.Array,
          JsavKind.True or JsavKind.False => SaveValueKind.Bool,
          JsavKind.String => SaveValueKind.Text,
          JsavKind.Number => _node.IsFloat ? SaveValueKind.Float : SaveValueKind.Integer,
          _ => SaveValueKind.Null,
        };
      }
    }

    public bool HasChildren => (_node.Kind == JsavKind.Object && _node.Members.Count > 0 && Kind != SaveValueKind.Hash) ||
                               (_node.Kind == JsavKind.Array && _node.Items.Count > 0);

    /// <summary>The value as text ("true", "12", "1.500000", a string).</summary>
    public string Raw => _node.Kind switch
    {
      JsavKind.True => "true",
      JsavKind.False => "false",
      JsavKind.String or JsavKind.Number => _node.Value,
      JsavKind.Null => "null",
      _ => _node.ToJson(),
    };

    public string HashText => _node.IsHash(out uint h) ? SaveNames.Show(h) : "";

    public string KeyText => _isBlock ? _path : _key != null ? SaveNames.Key(_key) : "[" + _index + "]";

    public string PathText => _path;

    public string Label => Kind switch
    {
      SaveValueKind.Object => KeyText + "  {" + _node.Members.Count + "}",
      SaveValueKind.Array => KeyText + "  [" + _node.Items.Count + "]",
      SaveValueKind.Hash => KeyText + " = " + HashText,
      SaveValueKind.Text => KeyText + " = \"" + Raw + "\"",
      _ => KeyText + " = " + Raw,
    };

    public override string ToString() => Label;

    public string Description
    {
      get
      {
        var sb = new StringBuilder();
        uint keyHash = _key != null ? JsavNode.KeyHash(_key) : 0;
        if (keyHash != 0)
          sb.AppendLine("Key hash: 0x" + keyHash.ToString("X8", CultureInfo.InvariantCulture) + (SaveNames.Find(keyHash) == null ? " (name not known)" : ""));
        _node.IsHash(out uint valueHash);
        sb.AppendLine("Kind: " + Kind switch
        {
          SaveValueKind.Object => "group of " + _node.Members.Count + " values",
          SaveValueKind.Array => "list of " + _node.Items.Count,
          SaveValueKind.Hash => "hashed name (0x" + valueHash.ToString("X8", CultureInfo.InvariantCulture) + ")",
          SaveValueKind.Bool => "yes/no",
          SaveValueKind.Integer => "whole number",
          SaveValueKind.Float => "number",
          SaveValueKind.Text => "text",
          _ => "empty",
        });
        sb.Append("Block: " + (_block.IsScript ? "script" : "code") + " block " + SaveNames.Show(_block.NameHash) + (_block.Changed ? " (changed)" : ""));
        return sb.ToString();
      }
    }

    public IEnumerable<SaveTreeItem> Children()
    {
      if (Kind == SaveValueKind.Object)
      {
        foreach (var kv in _node.Members)
          yield return new SaveTreeItem(_block, kv.Value, kv.Key, -1, _path + " / " + SaveNames.Key(kv.Key), false);
      }
      else if (Kind == SaveValueKind.Array)
      {
        for (int i = 0; i < _node.Items.Count; i++)
          yield return new SaveTreeItem(_block, _node.Items[i], null, i, _path + " / [" + i + "]", false);
      }
    }

    /// <summary>Sets the value from <paramref name="text"/> in the kind it has; marks the block changed.</summary>
    public bool TrySet(string text, out string error)
    {
      error = "";
      switch (Kind)
      {
        case SaveValueKind.Bool:
          _node.SetBool(text == "true");
          break;
        case SaveValueKind.Integer:
          if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) { error = "Not a whole number."; return false; }
          _node.SetInteger(l);
          break;
        case SaveValueKind.Float:
          if (!double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || double.IsNaN(d) || double.IsInfinity(d))
          {
            error = "Not a number.";
            return false;
          }
          _node.SetFloat(d);
          break;
        case SaveValueKind.Text:
          _node.SetString(text);
          break;
        case SaveValueKind.Hash:
          uint h;
          if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
          {
            if (!uint.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h)) { error = "Not a hash."; return false; }
          }
          else if (text.Length > 0)
          {
            h = SaveNames.Joaat(text);
          }
          else
          {
            error = "Enter a name or a hash.";
            return false;
          }
          _node.SetHash(h);
          break;
        default:
          error = "Groups and lists are changed through their values.";
          return false;
      }
      _block.MarkChanged();
      return true;
    }
  }

  /// <summary>The flow flags SparkIV knows by name, for the Story flags tab (the flags themselves: <see cref="SaveFlowFlags"/>).</summary>
  internal static class SaveFlags
  {
    public static SaveFlowFlags? Find(JsavDocument doc) => SaveFlowFlags.Find(doc);

    /// <summary>The flow flags SparkIV knows by name (from its name lists): the missions' and chapters' states.</summary>
    public static List<KeyValuePair<uint, string>> Known()
    {
      var states = new[] { "complete", "completed", "open", "start", "started", "ready", "success", "failed", "unlocked", "saved" };
      var list = new List<KeyValuePair<uint, string>>();
      foreach (var kv in ScriptTypesVI.AllHashStrings())
      {
        string s = kv.Value;
        if (!s.StartsWith("flow", StringComparison.OrdinalIgnoreCase) || s.Length < 8 || s.Contains(' ', StringComparison.Ordinal)) continue;
        bool chapter = s.StartsWith("flowchapter", StringComparison.OrdinalIgnoreCase);
        bool state = false;
        foreach (string st in states) if (s.EndsWith(st, StringComparison.OrdinalIgnoreCase)) { state = true; break; }
        if (chapter || state) list.Add(kv);
      }
      list.Sort((a, b) => string.Compare(a.Value, b.Value, StringComparison.OrdinalIgnoreCase));
      return list;
    }
  }

  /// <summary>A flow flag in the list of the Story flags tab.</summary>
  public sealed class SaveFlagItem
  {
    public SaveFlagItem(uint hash, string name, bool set)
    {
      Hash = hash;
      Name = name;
      IsSet = set;
    }

    public uint Hash { get; }
    public string Name { get; }
    public bool IsSet { get; set; }
    /// <summary>The hash beside a named flag; "name not known" beside one shown by its hash.</summary>
    public string HashText => Name.StartsWith("0x", StringComparison.Ordinal) ? "name not known" : "0x" + Hash.ToString("X8", CultureInfo.InvariantCulture);
  }

  /// <summary>What a slot save tells of the story, as far as its keys are known.</summary>
  internal sealed class SaveStory
  {
    // keys read from the game's saves (their names are not known): the game clock block and its fields, the script
    // block that lists missions by their codes ("int_prolo"), and that list's code field
    private const uint ClockBlock = 0x765FB4E3, ClockHour = 0xC8893D05, ClockMinute = 0xFB8C5018, ClockDay = 0xDBCB068B,
                       ClockMonth = 0xBB64A995, ClockYear = 0x9EBBBABF;
    private const uint MissionBlock = 0x5299E475, MissionList = 0x7ED0C5AF, MissionCode = 0xEA0DDFB4;

    public string? Clock { get; private set; }
    public List<string> Chapters { get; } = new List<string>();
    public List<string> Missions { get; } = new List<string>();

    public static SaveStory Read(JsavDocument doc)
    {
      var story = new SaveStory();
      foreach (var block in doc.Blocks)
      {
        try
        {
          uint name = block.NameHash;
          if (!block.IsScript && name == ClockBlock && Inner(block, 2) is JsavNode clock)
          {
            string V(uint key) => clock.Get(key)?.Value ?? "?";
            story.Clock = "Game clock: " + V(ClockHour).PadLeft(2, '0') + ":" + V(ClockMinute).PadLeft(2, '0') + ", day " + V(ClockDay) +
                          ", month " + V(ClockMonth) + ", year " + V(ClockYear);
          }
          if (block.IsScript && name == MissionBlock && Inner(block, 3)?.Get(MissionList) is JsavNode list && list.Kind == JsavKind.Array)
          {
            foreach (var entry in list.Items)
              if (entry.Get(MissionCode) is JsavNode code && code.IsHash(out uint h))
                story.Missions.Add(SaveNames.Show(h));
          }
          // chapter tags: any hashed value named flowchapter...
          if (block.Text.Contains("\"$data\"", StringComparison.Ordinal)) Collect(block.Root, story.Chapters);
        }
        catch (System.Text.Json.JsonException) { }
      }
      return story;
    }

    private static JsavNode? Inner(JsavBlock block, int depth)
    {
      JsavNode n = block.Root;
      for (int i = 0; i < depth && n.Kind == JsavKind.Object && n.Members.Count == 1; i++) n = n.Members[0].Value;
      return n;
    }

    private static void Collect(JsavNode node, List<string> chapters)
    {
      if (node.IsHash(out uint h))
      {
        string? s = SaveNames.Find(h);
        if (s != null && s.StartsWith("flowchapter", StringComparison.OrdinalIgnoreCase) && !chapters.Contains(s)) chapters.Add(s);
        return;
      }
      foreach (var kv in node.Members) Collect(kv.Value, chapters);
      foreach (var x in node.Items) Collect(x, chapters);
    }
  }
}
