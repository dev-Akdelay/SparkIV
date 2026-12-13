/**********************************************************************\

 RageLib - SparkIV
 GTA VI story flow: the story graph of story000 and moving a save's story on to a later mission.

 The graph is levels/americas/script_data.rpf/flow_core.zmt of pack/story000/story000.rpf (table-form metadata).
 Its root holds a header {name, version} (the same pair as the head of the save's story graph block) and
 nodeData, a hash table of 16-slot groups (16 control bytes, then 16 entries of 0x40 bytes: u32 node id, u64 node
 type, a map of connections {key -> nodes it activates, nodes it deactivates}, a u32, the node's condition types).
 Node parameters are maps parameter -> (node -> value) by value type at root+0x30; condition parameters the same at
 root+0x180, keyed by (node << 32 | condition index). A node's content id is a GUID; the content records of
 levels/americas/script/scriptdatb_final.rpf (.zdatb) are {GUID, u32 joaat of the content's name, u32 kind}: the
 name of a story mission's content is its mission id (missions.meta).

 A save keeps the graph's state in the script block 0xD9851844: the active nodes {id, state, flags} and nodes done.
 The game goes on from there: a mission is offered when its node is active.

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
using RageLib.GtaVI.Meta;

#nullable enable

namespace RageLib.GtaVI.Save
{
  /// <summary>The story graph of story000 (flow_core.zmt) with the content records that name its mission nodes.</summary>
  public sealed class GtaVIStoryGraph
  {
    public sealed class Node
    {
      public uint Id;
      public ulong Type;
      public readonly List<Connection> Connections = new List<Connection>();
      public ulong[] Conditions = Array.Empty<ulong>();
    }

    public sealed class Connection
    {
      public uint Key;
      public uint[] Activates = Array.Empty<uint>();
      public uint[] Deactivates = Array.Empty<uint>();
    }

    /// <summary>The graph's name hash and version, as the save's story block repeats them.</summary>
    public uint Name { get; private set; }
    public int Version { get; private set; }

    public Dictionary<uint, Node> Nodes { get; } = new Dictionary<uint, Node>();

    /// <summary>The node the story starts from (the one no other node leads to).</summary>
    public uint Start { get; private set; }

    /// <summary>Every flag the graph sets or tests: the story's own flags.</summary>
    public HashSet<uint> StoryFlags { get; } = new HashSet<uint>();

    /// <summary>The flag a mission node sets when it is done (parameter 0x6B2D33C9).</summary>
    public Dictionary<uint, uint> MissionFlag { get; } = new Dictionary<uint, uint>();

    /// <summary>The flag a flag node sets or tests (parameter 0x6E4A88BF).</summary>
    public Dictionary<uint, uint> NodeFlag { get; } = new Dictionary<uint, uint>();

    /// <summary>The flag a condition tests, by (node &lt;&lt; 32 | condition index).</summary>
    public Dictionary<ulong, uint> ConditionFlag { get; } = new Dictionary<ulong, uint>();

    /// <summary>A node's content: the joaat of the content's name (a mission id for missions) and its kind.</summary>
    public Dictionary<uint, (uint Name, uint Kind)> Content { get; } = new Dictionary<uint, (uint, uint)>();

    /// <summary>The content id (GUID) of a content node.</summary>
    public Dictionary<uint, Guid> ContentId { get; } = new Dictionary<uint, Guid>();

    /// <summary>The kind of content of a story mission.</summary>
    public const uint StoryMissionKind = 0x303B6E25;

    private const uint ParamMissionFlag = 0x6B2D33C9, ParamFlag = 0x6E4A88BF, ParamContentId = 0xF22C0512;

    public static GtaVIStoryGraph Read(byte[] flowCore, byte[] contentRecords)
    {
      var doc = PsinDocument.Read(flowCore);
      var root = doc.Root ?? throw new InvalidDataException("The story graph has no root.");
      var g = new GtaVIStoryGraph();
      byte[] r = root.Data;
      g.Name = BinaryPrimitives.ReadUInt32LittleEndian(r);
      g.Version = BinaryPrimitives.ReadInt32LittleEndian(r.AsSpan(4));

      // nodeData: {u32 groups, u32 count, pointer}
      int groups = BinaryPrimitives.ReadInt32LittleEndian(r.AsSpan(0x20));
      var (gb, go) = At(doc, BinaryPrimitives.ReadUInt64LittleEndian(r.AsSpan(0x28)));
      for (int grp = 0; grp < groups; grp++)
      {
        int at = go + grp * 0x410;
        for (int i = 0; i < 16; i++)
        {
          if ((gb[at + i] & 0x80) != 0) continue;
          int e = at + 0x10 + i * 0x40;
          var node = new Node
          {
            Id = BinaryPrimitives.ReadUInt32LittleEndian(gb.AsSpan(e)),
            Type = BinaryPrimitives.ReadUInt64LittleEndian(gb.AsSpan(e + 8)),
          };
          int connCount = BinaryPrimitives.ReadUInt16LittleEndian(gb.AsSpan(e + 0x20));
          if (connCount > 0)
          {
            var (cb, co) = At(doc, BinaryPrimitives.ReadUInt64LittleEndian(gb.AsSpan(e + 0x18)));
            for (int k = 0; k < connCount; k++)
            {
              int ce = co + k * 0x28;
              node.Connections.Add(new Connection
              {
                Key = (uint)BinaryPrimitives.ReadUInt64LittleEndian(cb.AsSpan(ce)),
                Activates = U32Array(doc, cb, ce + 8),
                Deactivates = U32Array(doc, cb, ce + 0x18),
              });
            }
          }
          int condCount = BinaryPrimitives.ReadInt32LittleEndian(gb.AsSpan(e + 0x30));
          if (condCount > 0)
          {
            var (db, dof) = At(doc, BinaryPrimitives.ReadUInt64LittleEndian(gb.AsSpan(e + 0x38)));
            node.Conditions = new ulong[condCount];
            for (int k = 0; k < condCount; k++) node.Conditions[k] = BinaryPrimitives.ReadUInt64LittleEndian(db.AsSpan(dof + k * 8));
          }
          g.Nodes[node.Id] = node;
        }
      }

      // node parameters (keyed by node): the hash map is the second typed map, GUIDs the sixth
      foreach (var (param, node, value) in TypedMap(doc, r, 0x30, 1, keyIs64: false))
      {
        if (param == ParamMissionFlag) g.MissionFlag[(uint)node] = BinaryPrimitives.ReadUInt32LittleEndian(value.Span);
        else if (param == ParamFlag) g.NodeFlag[(uint)node] = BinaryPrimitives.ReadUInt32LittleEndian(value.Span);
      }
      foreach (var (param, node, value) in TypedMap(doc, r, 0x30, 5, keyIs64: false))
        if (param == ParamContentId && value.Length >= 16) g.ContentId[(uint)node] = new Guid(value.Span.Slice(0, 16));
      // condition parameters (keyed by node << 32 | index)
      foreach (var (param, key, value) in TypedMap(doc, r, 0x180, 1, keyIs64: true))
        if (param == ParamFlag) g.ConditionFlag[key] = BinaryPrimitives.ReadUInt32LittleEndian(value.Span);

      // the content records: {GUID, u32 name, u32 kind}
      foreach (var (node, id) in g.ContentId)
      {
        int i = contentRecords.AsSpan().IndexOf(id.ToByteArray());
        if (i >= 0 && i + 24 <= contentRecords.Length)
          g.Content[node] = (BinaryPrimitives.ReadUInt32LittleEndian(contentRecords.AsSpan(i + 16)), BinaryPrimitives.ReadUInt32LittleEndian(contentRecords.AsSpan(i + 20)));
      }
      if (g.Nodes.Count == 0) throw new InvalidDataException("The story graph has no nodes.");
      var reached = new HashSet<uint>(g.Nodes.Values.SelectMany(n => n.Connections).SelectMany(c => c.Activates));
      g.Start = g.Nodes.Keys.Where(id => !reached.Contains(id)).OrderBy(id => id).FirstOrDefault();
      g.StoryFlags.UnionWith(g.MissionFlag.Values);
      g.StoryFlags.UnionWith(g.NodeFlag.Values);
      g.StoryFlags.UnionWith(g.ConditionFlag.Values);
      for (int c = 1; c <= 7; c++)
      {
        g.StoryFlags.Add(GtaVIMissionCatalog.Joaat("flowchapter" + c));
        g.StoryFlags.Add(GtaVIMissionCatalog.Joaat("flowchapter" + c + "complete"));
      }
      g.StoryFlags.Add(GtaVIMissionCatalog.Joaat("flowintroprologuecomplete"));
      return g;
    }

    /// <summary>The block and offset a table-form pointer names: the block in bits 0-11, the offset from bit 20.</summary>
    private static (byte[] block, int offset) At(PsinDocument doc, ulong raw)
    {
      int block = (int)(raw & 0xFFF);
      long offset = (long)(raw >> 20);
      if (block < 1 || block > doc.Blocks.Count || offset > doc.Blocks[block - 1].Data.Length)
        throw new InvalidDataException("A pointer of the story graph is out of range.");
      return (doc.Blocks[block - 1].Data, (int)offset);
    }

    private static uint[] U32Array(PsinDocument doc, byte[] data, int at)
    {
      int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
      if (count <= 0) return Array.Empty<uint>();
      var (b, o) = At(doc, BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at + 8)));
      var list = new uint[count];
      for (int i = 0; i < count; i++) list[i] = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o + i * 4));
      return list;
    }

    /// <summary>
    /// The entries of one typed map of a parameter store (14 maps of 0x18 bytes from <paramref name="store"/> in the
    /// root): {parameter, key, value bytes}.
    /// </summary>
    private static IEnumerable<(uint param, ulong key, ReadOnlyMemory<byte> value)> TypedMap(PsinDocument doc, byte[] root, int store, int index, bool keyIs64)
    {
      int m = store + index * 0x18;
      int count = BinaryPrimitives.ReadUInt16LittleEndian(root.AsSpan(m + 0x10));
      if (count == 0) yield break;
      ulong outerPtr = BinaryPrimitives.ReadUInt64LittleEndian(root.AsSpan(m + 8));
      var (ob, oo) = At(doc, outerPtr);
      int outerSize = (int)doc.Classes[doc.Blocks[(int)(outerPtr & 0xFFF) - 1].Type].Size;
      for (int k = 0; k < count; k++)
      {
        int e = oo + k * outerSize;
        uint param = BinaryPrimitives.ReadUInt32LittleEndian(ob.AsSpan(e));
        ulong innerPtr = BinaryPrimitives.ReadUInt64LittleEndian(ob.AsSpan(e + 0x10));
        int innerCount = BinaryPrimitives.ReadUInt16LittleEndian(ob.AsSpan(e + 0x18));
        if (innerCount == 0) continue;
        var (ib, io) = At(doc, innerPtr);
        int innerSize = (int)doc.Classes[doc.Blocks[(int)(innerPtr & 0xFFF) - 1].Type].Size;
        for (int j = 0; j < innerCount; j++)
        {
          int ie = io + j * innerSize;
          ulong key = keyIs64 ? BinaryPrimitives.ReadUInt64LittleEndian(ib.AsSpan(ie)) : BinaryPrimitives.ReadUInt32LittleEndian(ib.AsSpan(ie));
          int valueAt = keyIs64 ? 8 : 4;
          yield return (param, key, new ReadOnlyMemory<byte>(ib, ie + valueAt, innerSize - valueAt));
        }
      }
    }
  }

  /// <summary>
  /// Moves a save's story graph on to a later story mission, as playing would: the story missions before it are
  /// passed in the order of the story, the steps between them (calls, messages, waits) are taken, and what the
  /// story opens on the way (side content) is opened but not played.
  /// </summary>
  public sealed class GtaVIStorySimulator
  {
    // connection keys (joaat of their names)
    private const uint Continue = 0x304D4EDD, Completed = 909007663, Pass = 3787514417, Activated = 2226212209, Unlocked = 427136516,
                       Option1 = 3158026753, Option2 = 3463859830, Received = 2853792046, Read = 1155235276;
    private static readonly uint[] OutcomeKeys = { Completed, Pass, Option1, Continue, Received, Read };
    private static readonly HashSet<uint> OnActivation = new HashSet<uint> { Activated, Unlocked, Received };

    // Node types the game's saves keep active (they wait for something) and keep as done; the others pass at once.
    private static readonly HashSet<ulong> Waiting = new HashSet<ulong>
    {
      0x16A2BA4BA3D0C830UL, 0x1868B8DD8CAC6A0DUL, 0x23BC0E2067BBCB8DUL, 0x2F5A98EF235161AEUL, 0x30E5236831DD0E51UL, 0x3110876715756AF4UL, 0x35A6102BAC061A71UL,
      0x35D4C7240A9E5AACUL, 0x3A48571F839379A0UL, 0x3B9BF9EAD06717C1UL, 0x3D9916A23DDE7511UL, 0x3EBC1E63DCDE6B8BUL, 0x40836152C8480D3CUL, 0x46A3AA4EE113F19BUL,
      0x49269997B11E4EFDUL, 0x5A8957FAC7B14108UL, 0x5B5FB3449DE98C07UL, 0x5CCD7730774944E5UL, 0x72D5B19ECF23049CUL, 0x86EA4BC735B566C9UL, 0x8EA8F71F7CF3A042UL,
      0x9E78A8055536758EUL, 0xA46FAA0E1AFF04C3UL, 0xA4A8DB73C5E77119UL, 0xB5DACFE62A7D6EA8UL, 0xB72F3453A67D7D8AUL, 0xB891AFDCC2DD5A3DUL, 0xCB534CDB70184CA5UL,
      0xCE3F76348CF58517UL, 0xD07DB4DC1A107DF0UL, 0xD65A6753FD8FADC9UL, 0xDC63277907CA3439UL, 0xDD87B432A17B1797UL, 0xE3F0759D28B5F6A0UL, 0xE49121B971AE5889UL,
      0xE9EB8AF7845FCF13UL, 0xF05743E8F22560AFUL, 0xF7D90EE0B8418288UL, 0xFC588BAD7D923FFFUL,
    };
    private static readonly HashSet<ulong> KeptDone = new HashSet<ulong>
    {
      0x04D9F8ECB1DED448UL, 0x17CCC125EDF2C9D2UL, 0x1868B8DD8CAC6A0DUL, 0x23BC0E2067BBCB8DUL, 0x2B21EA5E26409D27UL, 0x2F5A98EF235161AEUL, 0x30E5236831DD0E51UL,
      0x3110876715756AF4UL, 0x35D4C7240A9E5AACUL, 0x3A48571F839379A0UL, 0x3B9BF9EAD06717C1UL, 0x3C22AEF73C4BC138UL, 0x3D9916A23DDE7511UL, 0x3EBC1E63DCDE6B8BUL,
      0x40836152C8480D3CUL, 0x46A3AA4EE113F19BUL, 0x4920AFFCCE4494D1UL, 0x49269997B11E4EFDUL, 0x599AA6BD74F08A8CUL, 0x5A8957FAC7B14108UL, 0x5B5FB3449DE98C07UL,
      0x5CCD7730774944E5UL, 0x61A532D5107267D4UL, 0x6ED504043F38198DUL, 0x72D5B19ECF23049CUL, 0x86B0EA7C0ABE3CF3UL, 0x86EA4BC735B566C9UL, 0x87876B39932B9263UL,
      0x89DCCAB8274868EAUL, 0x8BC1ED564994CE54UL, 0x8EA8F71F7CF3A042UL, 0x92BAE128E46CECEFUL, 0x933D1311F27245FFUL, 0x97D8D62D366FA0E8UL, 0x9D0A8BB4AEA6BE69UL,
      0x9E78A8055536758EUL, 0x9ECDB0966C45BF68UL, 0x9FBBADD61552DC31UL, 0xA46FAA0E1AFF04C3UL, 0xA4A8DB73C5E77119UL, 0xA9D9D69823F04CC4UL, 0xB194B164528BADEDUL,
      0xB23D20907371556AUL, 0xB41C7B269B7295EAUL, 0xB4BE0E40DCBD42FCUL, 0xB72F3453A67D7D8AUL, 0xB891AFDCC2DD5A3DUL, 0xBB9AAA1419475FD7UL, 0xBCC729860242158EUL,
      0xC5F50286C8BCA27FUL, 0xCB534CDB70184CA5UL, 0xCB62622B63524B29UL, 0xCB860FB089452B43UL, 0xCDA832E2E5E4BEC6UL, 0xCE3F76348CF58517UL, 0xD65A6753FD8FADC9UL,
      0xDA783ED1C652DD46UL, 0xDC63277907CA3439UL, 0xDD87B432A17B1797UL, 0xDD9259E492D89ACCUL, 0xE27BB851FF398241UL, 0xE3F0759D28B5F6A0UL, 0xE49121B971AE5889UL,
      0xEF14BFF9569D1DD9UL, 0xF05743E8F22560AFUL, 0xF5DAAEDB83CA79DDUL, 0xF7D90EE0B8418288UL, 0xFC588BAD7D923FFFUL, 0xFD6790DF848733A8UL, 0xFEA4E5F071CFDA09UL,
    };
    // Waiting nodes without conditions that time alone completes (waits, calls, messages).
    private static readonly HashSet<ulong> PassWithoutCondition = new HashSet<ulong>
    {
      0xA46FAA0E1AFF04C3UL, 0xD65A6753FD8FADC9UL, 0xCB534CDB70184CA5UL, 0xB72F3453A67D7D8AUL, 0x2F5A98EF235161AEUL,
    };
    // Conditions met by playing on (time passed, time of day, the character played, the story's own state).
    private static readonly HashSet<ulong> ConditionsMet = new HashSet<ulong>
    {
      0x52B054550009A39DUL, 0x8E38E8EAE8276A22UL, 0x1BB642A26F45F70FUL, 0x54BEAF53072B99F7UL, 0xB18B520FA5BB927DUL, 0x3CA0F5D944FE1DA8UL,
      0x1C89947274609F5BUL, 0xA2859F09933962E4UL, 0xC35FDAB1E8288140UL, 0x915FDF5939A84AC9UL, 0x1D7E06DCC267608FUL, 0x3E86E6A04D86277BUL,
      0x5DEA859783506FB1UL,
    };
    private const ulong JoinType = 0x1868B8DD8CAC6A0DUL;           // waits for all nodes that lead to it
    private const ulong SetFlagType = 0xFEA4E5F071CFDA09UL;        // sets its flag
    private const ulong FlagBranchType = 0xCDA832E2E5E4BEC6UL;     // option1 when its flag is set, else option2
    private const ulong FlagSetCondition = 0x04D39F78559426A5UL;   // met when the condition's flag is set
    private const ulong FlagClearCondition = 0xF3C54A394CE4EA0BUL; // met when it is not set
    private const int ContentCost = 40;

    private readonly GtaVIStoryGraph _g;
    private readonly Dictionary<uint, List<uint>> _pred = new Dictionary<uint, List<uint>>();
    private readonly Dictionary<uint, List<uint>> _byName = new Dictionary<uint, List<uint>>();
    private readonly Queue<uint> _queue = new Queue<uint>();
    private readonly HashSet<uint> _activationFired = new HashSet<uint>();
    private readonly HashSet<uint> _fired = new HashSet<uint>();

    public Dictionary<uint, (short State, short Flags)> Active { get; } = new Dictionary<uint, (short, short)>();
    public HashSet<uint> Done { get; } = new HashSet<uint>();
    public HashSet<uint> Flags { get; } = new HashSet<uint>();

    /// <summary>The story missions passed on the way, in order (their ids as given).</summary>
    public List<string> Passed { get; } = new List<string>();

    public GtaVIStorySimulator(GtaVIStoryGraph graph, IEnumerable<KeyValuePair<uint, (short, short)>> active, IEnumerable<uint> done, IEnumerable<uint> flags)
    {
      _g = graph;
      foreach (var n in graph.Nodes.Values)
        foreach (var c in n.Connections)
          foreach (uint a in c.Activates)
          {
            if (!_pred.TryGetValue(a, out var list)) _pred[a] = list = new List<uint>();
            if (!list.Contains(n.Id)) list.Add(n.Id);
          }
      foreach (var (node, content) in graph.Content)
      {
        if (!_byName.TryGetValue(content.Name, out var list)) _byName[content.Name] = list = new List<uint>();
        list.Add(node);
      }
      foreach (var kv in active) if (graph.Nodes.ContainsKey(kv.Key)) Active[kv.Key] = kv.Value;
      foreach (uint d in done) Done.Add(d);
      foreach (uint f in flags) Flags.Add(f);
      foreach (uint n in Active.Keys.ToList()) { _queue.Enqueue(n); OnActivate(n); }
      Settle(null);
    }

    /// <summary>The nodes of a mission id and of its variants (ids that start with it and "_").</summary>
    public List<uint> NodesOf(string id, IEnumerable<string> variants)
    {
      var list = new List<uint>();
      if (_byName.TryGetValue(GtaVIMissionCatalog.Joaat(id), out var exact)) list.AddRange(exact);
      if (list.Count > 0) return list;
      foreach (string v in variants)
        if (v.StartsWith(id + "_", StringComparison.OrdinalIgnoreCase) && _byName.TryGetValue(GtaVIMissionCatalog.Joaat(v), out var nodes))
          list.AddRange(nodes);
      return list;
    }

    private GtaVIStoryGraph.Node N(uint id) => _g.Nodes[id];

    private void Apply(GtaVIStoryGraph.Connection c)
    {
      foreach (uint a in c.Deactivates) Active.Remove(a);
      foreach (uint a in c.Activates)
      {
        if (Active.ContainsKey(a) || Done.Contains(a) || !_g.Nodes.ContainsKey(a)) continue;
        Active[a] = (1, 0);
        _queue.Enqueue(a);
        OnActivate(a);
      }
    }

    private void OnActivate(uint n)
    {
      if (!_activationFired.Add(n)) return;
      foreach (var c in N(n).Connections)
        if (OnActivation.Contains(c.Key)) Apply(c);
    }

    private GtaVIStoryGraph.Connection? Outcome(uint n, Dictionary<uint, int>? toward)
    {
      var node = N(n);
      var outcomes = node.Connections.Where(c => !OnActivation.Contains(c.Key)).ToList();
      if (outcomes.Count == 0) return null;
      if (node.Type == FlagBranchType && _g.NodeFlag.TryGetValue(n, out uint flag))
      {
        uint want = Flags.Contains(flag) ? Option1 : Option2;
        var branch = outcomes.FirstOrDefault(c => c.Key == want);
        if (branch != null) return branch;
      }
      if (toward != null)
      {
        GtaVIStoryGraph.Connection? best = null;
        int bestDistance = int.MaxValue;
        foreach (var c in outcomes)
          foreach (uint a in c.Activates)
            if (toward.TryGetValue(a, out int d) && d < bestDistance) { bestDistance = d; best = c; }
        if (best != null) return best;
      }
      foreach (uint k in OutcomeKeys)
      {
        var c = outcomes.FirstOrDefault(x => x.Key == k);
        if (c != null) return c;
      }
      return outcomes[0];
    }

    private void Complete(uint n, Dictionary<uint, int>? toward)
    {
      if (_g.MissionFlag.TryGetValue(n, out uint flag)) Flags.Add(flag);
      _fired.Add(n);
      Active.Remove(n);
      Done.Add(n);
      var c = Outcome(n, toward);
      if (c != null) Apply(c);
      foreach (var r in N(n).Connections)
        if (r.Key == Read) Apply(r);
    }

    private bool ConditionsHold(uint n)
    {
      var node = N(n);
      for (int i = 0; i < node.Conditions.Length; i++)
      {
        ulong c = node.Conditions[i];
        if (c == FlagSetCondition || c == FlagClearCondition)
        {
          bool set = _g.ConditionFlag.TryGetValue(((ulong)n << 32) | (uint)i, out uint flag) && Flags.Contains(flag);
          if (set != (c == FlagSetCondition)) return false;
        }
        else if (!ConditionsMet.Contains(c)) return false;
      }
      return true;
    }

    private bool PassesByItself(uint n)
    {
      var node = N(n);
      if (_g.Content.ContainsKey(n) || node.Connections.Count == 0) return false;
      if (node.Type == JoinType)
        return !_pred.TryGetValue(n, out var inputs) || inputs.All(p => _fired.Contains(p) || Done.Contains(p));
      if (node.Conditions.Length > 0) return ConditionsHold(n);
      return PassWithoutCondition.Contains(node.Type);
    }

    /// <summary>Runs what runs by itself: nodes that pass at once, and waits that playing on would end.</summary>
    private void Settle(Dictionary<uint, int>? toward)
    {
      for (int round = 0; round < 100000; round++)
      {
        while (_queue.Count > 0)
        {
          uint n = _queue.Dequeue();
          if (!Active.ContainsKey(n)) continue;
          var node = N(n);
          if (Waiting.Contains(node.Type)) continue;
          Active.Remove(n);
          if (KeptDone.Contains(node.Type)) Done.Add(n);
          if (node.Type == SetFlagType && _g.NodeFlag.TryGetValue(n, out uint flag)) Flags.Add(flag);
          if (_g.MissionFlag.TryGetValue(n, out uint mflag)) Flags.Add(mflag);
          _fired.Add(n);
          var c = Outcome(n, toward);
          if (c != null) Apply(c);
        }
        var ready = Active.Keys.Where(n => Waiting.Contains(N(n).Type) && PassesByItself(n)).ToList();
        if (ready.Count == 0) return;
        foreach (uint n in ready)
          if (Active.ContainsKey(n)) Complete(n, toward);
      }
    }

    /// <summary>The cost of the way from each node to one of <paramref name="targets"/> (steps through other content cost more).</summary>
    private Dictionary<uint, int> DistanceTo(ICollection<uint> targets)
    {
      var dist = new Dictionary<uint, int>();
      var open = new PriorityQueue<uint, int>();
      foreach (uint t in targets) { dist[t] = 0; open.Enqueue(t, 0); }
      while (open.TryDequeue(out uint x, out int dx))
      {
        if (dx > dist[x] || !_pred.TryGetValue(x, out var preds)) continue;
        foreach (uint p in preds)
        {
          int d = dx + (_g.Content.ContainsKey(p) && !targets.Contains(p) ? ContentCost : 1);
          if (!dist.TryGetValue(p, out int old) || d < old) { dist[p] = d; open.Enqueue(p, d); }
        }
      }
      return dist;
    }

    /// <summary>Takes the steps that lead to one of <paramref name="targets"/> until one of them is active.</summary>
    private bool MakeActive(List<uint> targets)
    {
      var set = new HashSet<uint>(targets);
      var dist = DistanceTo(set);
      for (int step = 0; step < 4000; step++)
      {
        Settle(dist);
        if (targets.Any(Active.ContainsKey)) return true;
        uint best = 0;
        int bestDistance = int.MaxValue;
        foreach (uint n in Active.Keys)
          if (!set.Contains(n) && dist.TryGetValue(n, out int d) && (d < bestDistance || (d == bestDistance && n < best))) { bestDistance = d; best = n; }
        if (bestDistance == int.MaxValue) return false;
        Complete(best, dist);
      }
      return false;
    }

    /// <summary>
    /// Plays the story on to <paramref name="target"/>: the missions of <paramref name="order"/> before it that are
    /// not done yet are passed (each as soon as the story allows it), then the target is made available.
    /// Returns false if the target cannot be reached from this save.
    /// </summary>
    public bool PlayTo(string target, IReadOnlyList<string> order, IReadOnlyCollection<string> variants)
    {
      var pending = new List<(string id, List<uint> nodes)>();
      foreach (string id in order)
      {
        if (string.Equals(id, target, StringComparison.OrdinalIgnoreCase)) break;
        var nodes = NodesOf(id, variants);
        if (nodes.Count == 0) continue;
        if (nodes.Any(Done.Contains) && !nodes.Any(Active.ContainsKey)) continue;
        pending.Add((id, nodes));
      }
      bool moved = true;
      while (moved && pending.Count > 0)
      {
        moved = false;
        for (int i = 0; i < pending.Count; i++)
        {
          var (id, nodes) = pending[i];
          if (nodes.Any(Done.Contains) && !nodes.Any(Active.ContainsKey))
          {
            // passed on the way to another one
            Passed.Add(id);
            pending.RemoveAt(i);
            moved = true;
            break;
          }
          if (!MakeActive(nodes)) continue;
          Complete(nodes.First(Active.ContainsKey), null);
          Settle(null);
          Passed.Add(id);
          pending.RemoveAt(i);
          moved = true;
          break;
        }
      }
      var targetNodes = NodesOf(target, variants);
      return targetNodes.Count > 0 && MakeActive(targetNodes);
    }
  }

  /// <summary>
  /// Changes a slot save so that the story goes on at a later story mission: the story graph's state (script block
  /// 0xD9851844) as playing to that mission would leave it, the flags the story sets on the way, the missions passed
  /// on the way in the mission records, and the load menu's mission. Rewards and side content of the missions passed
  /// this way are not given.
  /// </summary>
  public static class SaveStoryJump
  {
    private const uint ScriptWrapper = 0x24D043F2, ScriptInner = 0x45A134EC;
    private const uint GraphBlock = 0xD9851844, GraphState = 0xB1C573D9, GraphHead = 0x34A340F1, HeadName = 0xE30A73B2, HeadVersion = 0x53149A19;
    private const uint ActiveList = 0xAABFE8DB, DoneList = 0xE528EDB8, NodeId = 0xE30A73B2, NodeState = 0xFD24CF9C, NodeFlags = 0x7C27F103;
    private const uint ResumeBlock = 0xC99F0815, ResumeInner = 0xD1537274, ResumeLast = 0xAA203BC7, ResumeMission = 0x3E00C071;
    private const uint CodeWrapper = 0x7A47CB05, WorldEventsBlock = 0x749DFFA7, WorldEventsUnderWay = 0x948AEE30;

    public sealed class Result
    {
      public bool Reached;
      /// <summary>Played from the story's start (the target was played already in the save).</summary>
      public bool FromStart;
      public List<string> Passed = new List<string>();
      public int Active, Done, FlagsAdded;
    }

    private static JsavNode? GraphStateOf(JsavDocument doc, out JsavBlock? block)
    {
      block = doc.Blocks.FirstOrDefault(b => b.IsScript && b.Hash == GraphBlock);
      return block?.Root.Get(ScriptWrapper)?.Get(GraphBlock)?.Get(ScriptInner)?.Get(GraphState);
    }

    private static JsavNode? ResumeOf(JsavDocument doc, out JsavBlock? block)
    {
      block = doc.Blocks.FirstOrDefault(b => b.IsScript && b.Hash == ResumeBlock);
      return block?.Root.Get(ScriptWrapper)?.Get(ResumeBlock)?.Get(ScriptInner)?.Get(ResumeInner);
    }

    /// <summary>
    /// The mission the game starts again when the save is loaded (a save made at a mission's start), as its content
    /// id, or null when the save was made in free roam. Such a save goes on with that mission whatever its story
    /// state says, so the story cannot be moved on from it.
    /// </summary>
    public static Guid? MissionResumed(SaveGame save)
    {
      if (save.Document == null || ResumeOf(save.Document, out _)?.Get(ResumeMission) is not JsavNode m) return null;
      var data = m["$data"];
      return data != null && Guid.TryParse(data.Value, out Guid g) && g != Guid.Empty ? g : null;
    }

    /// <summary>Whether the save's story graph state is of this graph (its name and version).</summary>
    public static bool Matches(SaveGame save, GtaVIStoryGraph graph)
    {
      var head = save.Document == null ? null : GraphStateOf(save.Document, out _)?.Get(GraphHead);
      return head != null && long.TryParse(head.Get(HeadName)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long name) &&
             unchecked((uint)name) == graph.Name &&
             int.TryParse(head.Get(HeadVersion)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) && version == graph.Version;
    }

    /// <summary>
    /// The missions whose nodes are active in the save's story graph: those the story offers now (a mission and its
    /// variants count as the mission). Empty when the save's graph is of another graph.
    /// </summary>
    public static HashSet<GtaVIMission> OpenMissions(SaveGame save, GtaVIStoryGraph graph, GtaVIMissionCatalog catalog)
    {
      var open = new HashSet<GtaVIMission>();
      if (save.Document == null || !Matches(save, graph) || GraphStateOf(save.Document, out _)?.Get(ActiveList) is not JsavNode list) return open;
      var active = new HashSet<uint>();
      foreach (var item in list.Items)
        if (long.TryParse(item.Get(NodeId)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)) active.Add(unchecked((uint)id));
      var names = new HashSet<uint>();
      foreach (var (node, content) in graph.Content)
        if (active.Contains(node) && content.Kind == GtaVIStoryGraph.StoryMissionKind) names.Add(content.Name);
      foreach (var m in catalog.Missions)
        if (names.Contains(m.Hash)) open.Add(m.VariantOf ?? m);
      return open;
    }

    /// <summary>
    /// Plays the story of <paramref name="save"/> on to <paramref name="target"/> and writes the result into the
    /// save (not to disk). Nothing is changed when the target is not reached.
    /// </summary>
    public static Result Apply(SaveGame save, GtaVIStoryGraph graph, GtaVIMissionCatalog catalog, GtaVIMission target)
    {
      var doc = save.Document ?? throw new InvalidOperationException("The save holds no story blocks.");
      var state = GraphStateOf(doc, out var graphBlock) ?? throw new InvalidOperationException("The save holds no story graph.");
      if (!Matches(save, graph)) throw new InvalidOperationException("The save's story graph is of another version of the game.");
      var flags = SaveFlowFlags.Find(doc) ?? throw new InvalidOperationException("The save holds no story flags.");
      var missions = SaveMissionState.Find(doc) ?? throw new InvalidOperationException("The save holds no mission records.");
      var activeList = state.Get(ActiveList);
      var doneList = state.Get(DoneList);
      if (activeList?.Kind != JsavKind.Array || doneList?.Kind != JsavKind.Array) throw new InvalidOperationException("The save's story graph has no node lists.");

      var active = new List<KeyValuePair<uint, (short, short)>>();
      foreach (var item in activeList.Items)
      {
        if (!long.TryParse(item.Get(NodeId)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)) continue;
        short st = short.TryParse(item.Get(NodeState)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out short s) ? s : (short)1;
        short fl = short.TryParse(item.Get(NodeFlags)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out short f) ? f : (short)0;
        active.Add(new KeyValuePair<uint, (short, short)>(unchecked((uint)id), (st, fl)));
      }
      var done = new List<uint>();
      foreach (var item in doneList.Items)
        if (long.TryParse(item.Get(NodeId)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)) done.Add(unchecked((uint)id));

      var before = flags.Set;
      var variants = catalog.Missions.Select(m => m.Id).ToList();
      var order = catalog.StoryOrder();
      // From where the save is (keeps what was played besides the story); a mission already played is reached from
      // the story's start instead, with the story's own flags and records of the missions after it taken back.
      bool playedAlready = missions.Progress(target) == MissionProgress.Passed ||
                           catalog.Missions.Any(m => m.VariantOf == target && missions.Progress(m) == MissionProgress.Passed);
      var sim = new GtaVIStorySimulator(graph, active, done, before);
      var result = new Result { Reached = !playedAlready && sim.PlayTo(target.Id, order, variants) };
      if (!result.Reached)
      {
        var kept = before.Where(f => !graph.StoryFlags.Contains(f)).ToList();
        sim = new GtaVIStorySimulator(graph, new[] { new KeyValuePair<uint, (short, short)>(graph.Start, (1, 0)) }, Array.Empty<uint>(), kept);
        result.Reached = sim.PlayTo(target.Id, order, variants);
        result.FromStart = true;
      }
      if (!result.Reached) return result;

      // the story graph's state, both lists in the order of the ids as signed numbers
      activeList.Items.Clear();
      foreach (var (id, (st, fl)) in sim.Active.OrderBy(kv => unchecked((int)kv.Key)))
        activeList.Items.Add(JsavNode.NewObject((JsavNode.Key(NodeId), JsavNode.NewInteger(unchecked((int)id))),
                                                (JsavNode.Key(NodeState), JsavNode.NewInteger(st)),
                                                (JsavNode.Key(NodeFlags), JsavNode.NewInteger(fl))));
      doneList.Items.Clear();
      foreach (uint id in sim.Done.OrderBy(x => unchecked((int)x)))
        doneList.Items.Add(JsavNode.NewObject((JsavNode.Key(NodeId), JsavNode.NewInteger(unchecked((int)id)))));
      graphBlock!.MarkChanged();

      var had = new HashSet<uint>(before);
      if (result.FromStart)
        foreach (uint f in before)
          if (graph.StoryFlags.Contains(f) && !sim.Flags.Contains(f)) { flags.Change(f, false); had.Remove(f); }
      foreach (uint f in sim.Flags)
        if (had.Add(f)) { flags.Change(f, true); result.FlagsAdded++; }
      foreach (string id in sim.Passed)
      {
        missions.MarkPassed(GtaVIMissionCatalog.Joaat(id));
        result.Passed.Add(id);
      }
      if (result.FromStart)
      {
        // the story missions from the target on are not played yet (nor their variants)
        var passed = new HashSet<string>(sim.Passed, StringComparer.OrdinalIgnoreCase);
        foreach (string id in order.SkipWhile(id => !string.Equals(id, target.Id, StringComparison.OrdinalIgnoreCase)))
        {
          if (passed.Contains(id)) continue;
          missions.MarkNotPassed(GtaVIMissionCatalog.Joaat(id));
          foreach (string v in variants)
            if (v.StartsWith(id + "_", StringComparison.OrdinalIgnoreCase)) missions.MarkNotPassed(GtaVIMissionCatalog.Joaat(v));
        }
      }

      // A save made at a mission's start: the world events' list of what is under way (code block 0x749DFFA7,
      // 0x948AEE30) holds that mission; without it the game does not start it again.
      if (MissionResumed(save) != null &&
          doc.Blocks.FirstOrDefault(b => !b.IsScript && b.Hash == WorldEventsBlock) is JsavBlock events &&
          events.Root.Get(CodeWrapper)?.Get(WorldEventsBlock)?.Get(WorldEventsUnderWay) is JsavNode underWay)
      {
        underWay.Members.RemoveAll(kv => kv.Key == "$data");
        events.MarkChanged();
      }

      // no mission to start again on load
      if (ResumeOf(doc, out var resumeBlock) is JsavNode resume)
      {
        foreach (uint key in new[] { ResumeLast, ResumeMission })
          if (resume.Get(key)?["$data"] is JsavNode g) g.SetString(Guid.Empty.ToString());
        resumeBlock!.MarkChanged();
      }

      int storyPassed = sim.Passed.Count(id => catalog.ById(id) is GtaVIMission m && !m.IsOptional);
      int passedNow = result.FromStart ? storyPassed : save.StoryMissionsPassed + storyPassed;
      // The load menu's completion until the game saves again: about the share of story missions passed (the game
      // counts more than the story; it puts in its own number with its next save).
      float estimate = passedNow * 100f / Math.Max(1, catalog.Story.Count(m => !m.IsOptional));
      float percent = result.FromStart ? Math.Min(save.Percent, estimate) : Math.Max(save.Percent, estimate);
      save.SetSummary(target.Index, percent, target.Title.Length > 0 ? target.Title : target.Id, passedNow);
      result.Active = sim.Active.Count;
      result.Done = sim.Done.Count;
      return result;
    }
  }
}
