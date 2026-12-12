/**********************************************************************\

 RageLib - SparkIV
 GTA VI script programs: the type table (classes, interfaces, methods).

 GTA VI scripts are compiled from a .NET-style language. Every program carries
 the full type table it uses (its own classes plus stubs for the engine and
 library types it references): header +0x28 = type count, +0x30 = table of
 0x88-byte entries. Per type: +0x18 = joaat(lower-case full name, e.g.
 "system.string", "vector3"), +0x1C = index, +0x20 = parent type id (bit 31 =
 engine type), +0x28 / +0x30 = method table / count. Method entries are 0x20
 bytes: +0x00 = joaat(name) (case-sensitive, e.g. "GetFloat", ".ctor"),
 +0x04 = code offset of the implementation (-1 = abstract / engine),
 +0x18 = return type id (-1 = void), +0x1C = declaring type id.

 Names are not stored anywhere (only hashes); they come from an optional name
 list "script_names.txt" (one name per line) next to the executable or in
 %LOCALAPPDATA%\SparkIV. SparkIV hashes the names itself.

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
using RageLib.Common;

#nullable enable

namespace RageLib.GtaVI.Scripting
{
  public sealed class ScriptMethodVI
  {
    public int Index;
    public uint NameHash;
    /// <summary>Code offset of the implementation in this program, or -1.</summary>
    public int CodeOffset = -1;
    public uint ReturnType;
    public uint DeclaringType;
    /// <summary>Instance method (arg0 = this): bit 2 of the byte at +0x10.</summary>
    public bool Instance;
    /// <summary>vtable slot (u16 at +0x12; 0xFFFF = not virtual). Absolute for classes, relative for interfaces.</summary>
    public int Slot = -1;
    /// <summary>Declared parameters (joaat name, type id) for the few methods that carry them, else null.</summary>
    public List<(uint Name, uint Type)>? Params;
    public bool ReturnsVoid => ReturnType == 0xFFFFFFFF;
  }

  public sealed class ScriptTypeVI
  {
    public int Id;
    public uint NameHash;
    public uint Parent;
    public List<ScriptMethodVI> Methods = new List<ScriptMethodVI>();
    /// <summary>vtable (+0x58, count u16 at +0x7E): (target, program). Program 0xFF = engine method id, 0 = code
    /// offset in this program (bit 8 may be set), 1.. = code offset in that import.</summary>
    public List<(uint Target, uint Program)> Vtable = new List<(uint, uint)>();
    /// <summary>Base types and interfaces (+0x60, count u16 at +0x80): (type id, first vtable slot).</summary>
    public List<(uint Type, int Base)> Interfaces = new List<(uint, int)>();
  }

  /// <summary>Reads the type table of a script program and names types/methods from a name list.</summary>
  public sealed class ScriptTypesVI
  {
    public const uint EngineBit = 0x80000000;
    public const uint Void = 0xFFFFFFFF;

    public readonly List<ScriptTypeVI> Types = new List<ScriptTypeVI>();
    private readonly Dictionary<uint, string> _typeNames;
    private readonly Dictionary<uint, string> _methodNames;

    private ScriptTypesVI(Dictionary<uint, string> typeNames, Dictionary<uint, string> methodNames)
    {
      _typeNames = typeNames;
      _methodNames = methodNames;
    }

    public static ScriptTypesVI Read(ScriptProgramVI program, string? exePath)
    {
      var (tn, mn) = LoadNames(exePath);
      var r = new ScriptTypesVI(tn, mn);
      byte[] s = program.SystemData;
      try
      {
        var paramsAt = ReadParams(s, out long methodTable);
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(0x28));
        long table = Ptr(s, 0x30);
        if (count <= 0 || count > 0x10000 || table < 0 || table + (long)count * 0x88 > s.Length) return r;
        for (int t = 0; t < count; t++)
        {
          int o = (int)(table + t * 0x88L);
          var ty = new ScriptTypeVI
          {
            Id = t,
            NameHash = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(o + 0x18)),
            Parent = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(o + 0x20)),
          };
          long mt = Ptr(s, o + 0x28);
          uint mc = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(o + 0x30));
          if (mt >= 0 && mc < 0x1000 && mt + mc * 0x20L <= s.Length)
            for (int k = 0; k < mc; k++)
            {
              int e = (int)(mt + k * 0x20L);
              long global = methodTable >= 0 && e >= methodTable && (e - methodTable) % 0x20 == 0 ? (e - methodTable) / 0x20 : -1;
              ty.Methods.Add(new ScriptMethodVI
              {
                Index = k,
                NameHash = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(e)),
                CodeOffset = BinaryPrimitives.ReadInt32LittleEndian(s.AsSpan(e + 4)),
                ReturnType = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(e + 0x18)),
                DeclaringType = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(e + 0x1C)),
                Instance = (s[e + 0x10] & 4) != 0,
                Slot = BinaryPrimitives.ReadUInt16LittleEndian(s.AsSpan(e + 0x12)) is ushort sl && sl != 0xFFFF ? sl : -1,
                Params = global >= 0 && paramsAt.TryGetValue((int)global, out var ps) ? ps : null,
              });
            }
          // +0x28 holds other data for some type kinds: a real method table names this type as the declaring one
          // (in libraries the declaring id is in the library's global numbering, so only require one consistent value)
          if (ty.Methods.Count > 0 && ty.Methods.Exists(m => m.DeclaringType != ty.Methods[0].DeclaringType ||
                (m.ReturnType != Void && (m.ReturnType & EngineBit) == 0 && m.ReturnType >= 0x100000)))
            ty.Methods.Clear();
          // vtable and base/interface list
          int vn = BinaryPrimitives.ReadUInt16LittleEndian(s.AsSpan(o + 0x7E));
          long vt = Ptr(s, o + 0x58);
          if (vn > 0 && vn < 0x4000 && vt >= 0 && vt + vn * 8L <= s.Length)
            for (int k = 0; k < vn; k++)
              ty.Vtable.Add((BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan((int)(vt + k * 8L))),
                             BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan((int)(vt + k * 8L + 4)))));
          int ni = BinaryPrimitives.ReadUInt16LittleEndian(s.AsSpan(o + 0x80));
          long il = Ptr(s, o + 0x60);
          if (ni > 0 && ni < 0x400 && il >= 0 && il + ni * 8L <= s.Length)
            for (int k = 0; k < ni; k++)
              ty.Interfaces.Add((BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan((int)(il + k * 8L))),
                                 BinaryPrimitives.ReadInt32LittleEndian(s.AsSpan((int)(il + k * 8L + 4)))));
          r.Types.Add(ty);
        }
      }
      catch (ArgumentOutOfRangeException) { /* truncated table: keep what was read */ }
      return r;
    }

    /// <summary>
    /// Parameter info. Header +0x58 / +0x60 = count / table of all method entries (0x20 each; the per-type method
    /// tables point into it). Header +0x38 / +0x40 = count / table of 16-byte records {u64 parameter list, u32 global
    /// method index, u8 count, u8 flags (bit 0: the first entry describes the return value)}; parameter entries are
    /// 16 bytes {joaat(name), type id, 0, flags}. Only a few methods carry it.
    /// </summary>
    private static Dictionary<int, List<(uint, uint)>> ReadParams(byte[] s, out long methodTable)
    {
      var r = new Dictionary<int, List<(uint, uint)>>();
      methodTable = Ptr(s, 0x60);
      try
      {
        uint n = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(0x38));
        long t = Ptr(s, 0x40);
        if (t < 0 || n > 0x10000) return r;
        for (int i = 0; i < n; i++)
        {
          int o = (int)(t + i * 16L);
          long pl = Ptr(s, o);
          int method = BinaryPrimitives.ReadInt32LittleEndian(s.AsSpan(o + 8));
          int cnt = s[o + 12], flags = s[o + 13];
          if (pl < 0 || cnt == 0) continue;
          var list = new List<(uint, uint)>();
          for (int k = (flags & 1) != 0 ? 1 : 0; k < cnt; k++)
          {
            int p = (int)(pl + k * 16L);
            list.Add((BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(p)), BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(p + 4))));
          }
          r[method] = list;
        }
      }
      catch (ArgumentOutOfRangeException) { /* truncated: keep what was read */ }
      return r;
    }

    private static long Ptr(byte[] s, int at)
    {
      ulong v = BinaryPrimitives.ReadUInt64LittleEndian(s.AsSpan(at));
      return v >= ScriptProgramVI.SystemBase && v - ScriptProgramVI.SystemBase < (ulong)s.Length ? (long)(v - ScriptProgramVI.SystemBase) : -1;
    }

    /// <summary>Resolves type ids outside this table (types of imported programs): (their table, local index).</summary>
    public Func<uint, (ScriptTypesVI types, uint local)?>? External { get; set; }

    public ScriptTypeVI? Type(uint id) => id < Types.Count ? Types[(int)id] : null;

    /// <summary>The table and local index that define a (global) type id.</summary>
    private (ScriptTypesVI, uint)? Owner(uint id)
    {
      if ((id & EngineBit) != 0) return null;
      if (id < Types.Count) return (this, id);
      return External?.Invoke(id);
    }

    /// <summary>
    /// Engine (runtime) types: id 0x80000000 | index. Names identified by their
    /// joaat(lower-case full name) in the engine's runtime type table; these are
    /// the .NET base library types the language runtime provides.
    /// </summary>
    private static readonly Dictionary<uint, string> EngineNames = new Dictionary<uint, string>
    {
      [0x00] = "object", [0x01] = "ValueType", [0x02] = "Delegate", [0x03] = "MulticastDelegate", [0x05] = "Type",
      [0x06] = "string", [0x07] = "sbyte", [0x08] = "byte", [0x09] = "short", [0x0A] = "ushort", [0x0B] = "int",
      [0x0C] = "uint", [0x0D] = "long", [0x0E] = "ulong", [0x0F] = "float", [0x10] = "double", [0x11] = "bool",
      [0x12] = "char", [0x13] = "void", [0x14] = "Array", [0x15] = "Guid", [0x16] = "DateTime", [0x17] = "TimeSpan",
      [0x18] = "Activator", [0x23] = "EventArgs", [0x24] = "Convert", [0x25] = "Random", [0x26] = "Attribute",
      [0x27] = "FlagsAttribute", [0x29] = "Enum", [0x2D] = "GC", [0x47] = "System.Rage", [0x2E] = "Task", [0x3D] = "KeyValuePair`2", [0x46] = "Span`1", [0x48] = "Nullable`1",
      [0x4A] = "Dictionary`2", [0x51] = "IDisposable", [0x52] = "IComparable", [0x53] = "IEnumerable", [0x54] = "IEnumerator",
      [0x5B] = "IEnumerable`1", [0x5C] = "IEnumerator`1", [0x5D] = "ICollection`1", [0x5E] = "IList`1",
    };

    /// <summary>Engine types whose values take exactly one stack slot (primitives up to 8 bytes, references).</summary>
    private static readonly HashSet<uint> EngineOneSlot = new HashSet<uint>
    {
      0x00, 0x02, 0x03, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11, 0x12, 0x14, 0x16, 0x17,
      0x25, 0x29, 0x2E, 0x4A, 0x51, 0x52, 0x53, 0x54, 0x5B, 0x5C, 0x5D, 0x5E,
    };

    /// <summary>True when a value of this type is known to take one stack slot.</summary>
    public static bool IsOneSlotEngineType(uint id) => (id & EngineBit) != 0 && EngineOneSlot.Contains(id & ~EngineBit);

    /// <summary>Display name of a type id ("vector3", "string", or T_XXX / E_XX when unknown).</summary>
    public string TypeName(uint id)
    {
      if ((id & EngineBit) != 0)
        return EngineNames.TryGetValue(id & ~EngineBit, out var en) ? en : "E_" + (id & ~EngineBit).ToString("X", CultureInfo.InvariantCulture);
      var o = Owner(id);
      var t = o?.Item1.Type(o.Value.Item2);
      // uncertain names stay plain; the UI may mark them (UncertainIdentifiers)
      if (t != null && o!.Value.Item1._typeNames.TryGetValue(t.NameHash, out var n)) return n;
      return "T_" + id.ToString("X", CultureInfo.InvariantCulture);
    }

    public string? MethodName(uint hash) => _methodNames.TryGetValue(hash, out var n) ? n : null;

    /// <summary>Method slot <paramref name="slot"/> of type <paramref name="typeId"/>, or null.</summary>
    public ScriptMethodVI? Method(uint typeId, int slot)
    {
      var o = Owner(typeId);
      var t = o?.Item1.Type(o.Value.Item2);
      return t != null && slot >= 0 && slot < t.Methods.Count ? t.Methods[slot] : null;
    }

    /// <summary>"name" or "m_HASH" for a method.</summary>
    public string MethodDisplay(ScriptMethodVI m)
    {
      var n = MethodName(m.NameHash);
      if (n == null) return "m_" + m.NameHash.ToString("X8", CultureInfo.InvariantCulture);
      return n;   // uncertain names stay plain; the UI may mark them (UncertainIdentifiers)
    }

    /// <summary>Parameter name (from the name list) or null.</summary>
    public string? ParamName(uint hash) => hash != 0 && _methodNames.TryGetValue(hash, out var n) ? n : null;

    /// <summary>The method of type <paramref name="typeId"/> whose vtable slot field is <paramref name="slot"/>.</summary>
    public ScriptMethodVI? MethodBySlot(uint typeId, int slot)
    {
      var o = Owner(typeId);
      var t = o?.Item1.Type(o.Value.Item2);
      return t?.Methods.Find(m => m.Slot == slot);
    }

    /// <summary>
    /// Functions reached through vtables of this program's types (story scripts often carry no method tables):
    /// code offset -> (implementing type, method from an interface or base class, slot). The method is looked up
    /// in the interface whose slot range holds the slot, otherwise in the base classes by their slot field.
    /// </summary>
    public Dictionary<int, (ScriptTypeVI type, ScriptMethodVI? method, int slot)> VirtualImplementations(int codeLength)
    {
      var r = new Dictionary<int, (ScriptTypeVI, ScriptMethodVI?, int)>();
      foreach (var t in Types)
      {
        if (t.Vtable.Count == 0) continue;
        for (int j = 0; j < t.Vtable.Count; j++)
        {
          var (target, prog) = t.Vtable[j];
          if ((prog & 0xFF) != 0 || target >= (uint)codeLength || r.ContainsKey((int)target)) continue;
          ScriptMethodVI? m = null;
          // interfaces: the entry with the largest base <= j whose method list covers the slot
          foreach (var (it, b) in t.Interfaces.Where(x => x.Base > 0 && x.Base <= j).OrderByDescending(x => x.Base))
          {
            var im = MethodBySlot(it, j - b) ?? Method(it, j - b);
            if (im != null) { m = im; break; }
          }
          // base classes: method whose slot field is j
          if (m == null)
            foreach (var (bt, b) in t.Interfaces.Where(x => x.Base == 0 && (x.Type & EngineBit) == 0))
              if ((m = MethodBySlot(bt, j)) != null) break;
          m ??= t.Methods.Find(x => x.Slot == j);
          r[(int)target] = (t, m, j);
        }
      }
      return r;
    }

    /// <summary>Implemented methods by code offset (first one wins).</summary>
    public Dictionary<int, (ScriptTypeVI type, ScriptMethodVI method)> Implementations(int codeLength)
    {
      var r = new Dictionary<int, (ScriptTypeVI, ScriptMethodVI)>();
      foreach (var t in Types)
        foreach (var m in t.Methods)
          if (m.CodeOffset >= 0 && m.CodeOffset < codeLength && !r.ContainsKey(m.CodeOffset))
            r[m.CodeOffset] = (t, m);
      return r;
    }

    // ── names ───────────────────────────────────────────────────────────

    public static uint Joaat(string s)
    {
      uint h = 0;
      foreach (char c in s)
      {
        h += (byte)c; h += h << 10; h ^= h >> 6;
      }
      h += h << 3; h ^= h >> 11; h += h << 15;
      return h;
    }

    private static readonly object NamesLock = new object();
    private static string? _namesFor;
    private static (Dictionary<uint, string>, Dictionary<uint, string>)? _names;
    private static Dictionary<uint, int> _levels = new Dictionary<uint, int>();
    private static Dictionary<uint, int> _typeLevels = new Dictionary<uint, int>();
    private static Dictionary<uint, string> _hashStrings = new Dictionary<uint, string>();

    /// <summary>The string whose joaat is <paramref name="hash"/> ("$text" lines of the name list), or null.</summary>
    public static string? HashString(uint hash) { lock (NamesLock) return _hashStrings.TryGetValue(hash, out var s) ? s : null; }

    /// <summary>Like <see cref="HashString"/>, but reads the name lists first if no script has yet (for other
    /// viewers, such as the audio metadata one, that look hashes up in the same lists).</summary>
    public static string? LookupHashString(uint hash)
    {
      lock (NamesLock)
      {
        if (_names == null) LoadNames(null);
        return _hashStrings.TryGetValue(hash, out var s) ? s : null;
      }
    }

    /// <summary>All hashed string constants of the name list ("$text" lines), as (hash, text).</summary>
    public static List<KeyValuePair<uint, string>> AllHashStrings()
    {
      lock (NamesLock)
      {
        if (_names == null) LoadNames(null);
        return new List<KeyValuePair<uint, string>>(_hashStrings);
      }
    }

    /// <summary>A name from the list hashed as written (joaat, case-sensitive: methods, fields, save keys), or null.</summary>
    public static string? LookupName(uint hash)
    {
      lock (NamesLock)
      {
        if (_names == null) LoadNames(null);
        return _names!.Value.Item2.TryGetValue(hash, out var s) ? s : null;
      }
    }

    /// <summary>Confidence of a type name given as "@HASH Name ?" (0 = sure / not from such a line).</summary>
    public static int TypeLevel(uint hash) { lock (NamesLock) return _typeLevels.TryGetValue(hash, out int l) ? l : 0; }

    /// <summary>Confidence of a name from the list: 0 = sure (or not from the list), 1 = likely, 2 = guess.</summary>
    public static int NameLevel(uint hash) { lock (NamesLock) return _levels.TryGetValue(hash, out int l) ? l : 0; }

    public static string LevelText(int level) => level switch { 1 => "likely", 2 => "guess", _ => "sure" };

    private static (Dictionary<uint, string> types, Dictionary<uint, string> methods) LoadNames(string? exePath)
    {
      lock (NamesLock)
      {
        if (_names != null && _namesFor == exePath) return _names.Value;
        var types = new Dictionary<uint, string>();
        var methods = new Dictionary<uint, string>();
        var levels = new Dictionary<uint, int>();
        var typeLevels = new Dictionary<uint, int>();
        var hashStrings = new Dictionary<uint, string>();
        var identifiers = new Dictionary<string, NameConfidence>(StringComparer.Ordinal);
        var strings = new Dictionary<string, NameConfidence>(StringComparer.Ordinal);
        // .NET runtime names every program uses
        foreach (var n in new[] { ".ctor", ".cctor", "Finalize", "ToString", "Equals", "GetHashCode", "GetType" })
          methods[Joaat(n)] = n;
        // every list is read; the first one that names a hash wins, so the user's own lists override the one
        // shipped with SparkIV (Data\GTAVI.script_names.txt, generated from data/names/gtavi/strings.tsv)
        foreach (var file in new[]
        {
          exePath == null ? null : Path.Combine(Path.GetDirectoryName(exePath) ?? "", "script_names.txt"),
          Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SparkIV", "script_names.txt"),
          Path.Combine(AppContext.BaseDirectory, "Data", "GTAVI.script_names.txt"),
        })
        {
          if (file == null || !System.IO.File.Exists(file)) continue;
          try
          {
            foreach (var raw in System.IO.File.ReadLines(file))
            {
              string n = raw.Trim();
              if (n.Length == 0 || n.StartsWith("#", StringComparison.Ordinal)) continue;
              // confidence marker: "Name" = sure, "Name ?" = likely, "Name ??" = guess
              int level = 0;
              if (n.EndsWith("??", StringComparison.Ordinal)) { level = 2; n = n.Substring(0, n.Length - 2).TrimEnd(); }
              else if (n.EndsWith("?", StringComparison.Ordinal)) { level = 1; n = n.Substring(0, n.Length - 1).TrimEnd(); }
              if (n.Length == 0) continue;
              // "$text": a hashed string literal (bone / control names): joaat(text) is shown as joaat("text")
              if (n.StartsWith("$", StringComparison.Ordinal))
              {
                string str = n.Substring(1).Trim();
                if (str.Length > 0 && hashStrings.TryAdd(Joaat(str), str) && level > 0) strings.TryAdd(str, (NameConfidence)level);
                continue;
              }
              // "@HASH Name": a type name for a type hash (the hashed full name includes an unknown namespace)
              if (n.StartsWith("@", StringComparison.Ordinal))
              {
                int sp = n.IndexOf(' ');
                if (sp > 1 && uint.TryParse(n.Substring(1, sp - 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint th))
                {
                  string tn = n.Substring(sp + 1).Trim();
                  if (types.TryAdd(th, tn) && level > 0)
                  {
                    typeLevels.TryAdd(th, level);
                    identifiers.TryAdd(tn, (NameConfidence)level);
                  }
                }
                continue;
              }
              bool first = methods.TryAdd(Joaat(n), n);
              if (level > 0 && first)
              {
                levels.TryAdd(Joaat(n), level);
                identifiers.TryAdd(n, (NameConfidence)level);
              }
              types.TryAdd(Joaat(n.ToLowerInvariant()), n);
            }
          }
          catch (IOException) { /* names are optional */ }
        }
        _names = (types, methods);
        _levels = levels;
        _typeLevels = typeLevels;
        _hashStrings = hashStrings;
        _uncertainIdentifiers = identifiers;
        _uncertainStrings = strings;
        _namesFor = exePath;
        return _names.Value;
      }
    }

    private static Dictionary<string, NameConfidence> _uncertainIdentifiers = new Dictionary<string, NameConfidence>();
    private static Dictionary<string, NameConfidence> _uncertainStrings = new Dictionary<string, NameConfidence>();

    /// <summary>Type, method and parameter names of the name lists that are only likely or guessed.</summary>
    public static IReadOnlyDictionary<string, NameConfidence> UncertainIdentifiers { get { lock (NamesLock) return _uncertainIdentifiers; } }

    /// <summary>Hashed string literals (shown as joaat("text")) whose text is only likely or guessed.</summary>
    public static IReadOnlyDictionary<string, NameConfidence> UncertainStrings { get { lock (NamesLock) return _uncertainStrings; } }
  }
}
