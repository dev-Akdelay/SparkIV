/**********************************************************************\

 RageLib - SparkIV
 GTA VI save games: the story missions (the game's mission list) and what a
 slot save records of them.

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
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RageLib.GtaVI.Save
{
  /// <summary>One mission of the game's mission list (common.rpf\data\missions.meta).</summary>
  public sealed class GtaVIMission
  {
    /// <summary>UniqueMissionIndex: the number a save's header names its mission by.</summary>
    public int Index { get; init; }

    /// <summary>MissionId ("INT_PROLO", "CSC_DRT_CNVY").</summary>
    public string Id { get; init; } = "";

    /// <summary>joaat of the id: how saves record the mission, and the key of its title in the text database.</summary>
    public uint Hash { get; init; }

    /// <summary>The chapter, from the picture's name ("GRID_SML_L_CH2_…"): 1 to 5, 0 when it names none.</summary>
    public int Chapter { get; set; }

    /// <summary>The label of its description ("PROG_INT_PROLO_DESC_REPLAY") and that label's joaat (its text key).</summary>
    public string DescriptionLabel { get; init; } = "";
    public uint DescriptionHash { get; init; }

    /// <summary>The picture the load menu shows ("GRID_SML_L_CH1_INT_PROLO").</summary>
    public string Texture { get; init; } = "";

    /// <summary>The title and description in the language the texts were read in (empty when not read).</summary>
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>
    /// For a variant of a mission (a start at night, an ending for one character …): the mission it is a variant of,
    /// the one before it in the list with the same title and description. Null for a mission of its own.
    /// </summary>
    public GtaVIMission? VariantOf { get; set; }

    public bool IsVariant => VariantOf != null;

    /// <summary>
    /// A side mission: one of a chapter whose story missions are known (the game's story summary) that is not among
    /// them.
    /// </summary>
    public bool IsOptional { get; set; }

    public override string ToString() => Title.Length > 0 ? Title + " (" + Id + ")" : Id;
  }

  /// <summary>
  /// The game's missions: data/missions.meta (CMissions: per mission its UniqueMissionIndex, MissionId, description
  /// label and picture), with the titles and descriptions of the text database (global.zldbmt: a title's key is the
  /// joaat of the mission id, a description's the joaat of its label).
  /// </summary>
  public sealed class GtaVIMissionCatalog
  {
    private readonly Dictionary<uint, GtaVIMission> _byHash = new Dictionary<uint, GtaVIMission>();
    private readonly Dictionary<int, GtaVIMission> _byIndex = new Dictionary<int, GtaVIMission>();

    public List<GtaVIMission> Missions { get; } = new List<GtaVIMission>();

    /// <summary>The missions of their own, in story order: by chapter, then as the list has them.</summary>
    public List<GtaVIMission> Story { get; } = new List<GtaVIMission>();

    /// <summary>The text database the titles were read from (by key), or null.</summary>
    public Func<uint, string?>? Text { get; private set; }

    public GtaVIMission? ByHash(uint hash) => _byHash.TryGetValue(hash, out var m) ? m : null;
    public GtaVIMission? ByIndex(int index) => _byIndex.TryGetValue(index, out var m) ? m : null;

    /// <summary>
    /// Reads missions.meta. <paramref name="text"/> gives a text of the text database by key (null when there is
    /// none); without it titles and descriptions stay empty and variants are not found.
    /// </summary>
    public static GtaVIMissionCatalog Parse(string xml, Func<uint, string?>? text = null)
    {
      var catalog = new GtaVIMissionCatalog { Text = text };
      var root = XDocument.Parse(xml).Root ?? throw new FormatException("missions.meta has no root.");
      foreach (var item in root.Descendants("Item"))
      {
        string id = item.Element("MissionId")?.Value.Trim() ?? "";
        if (id.Length == 0) continue;
        int index = int.TryParse(item.Element("UniqueMissionIndex")?.Attribute("value")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
        string desc = item.Element("Description")?.Value.Trim() ?? "";
        string texture = item.Element("TextureName")?.Value.Trim() ?? "";
        var m = new GtaVIMission
        {
          Index = index,
          Id = id,
          Hash = Joaat(id),
          DescriptionLabel = desc,
          DescriptionHash = desc.Length > 0 ? Joaat(desc) : 0,
          Texture = texture,
        };
        var ch = Regex.Match(texture, @"_CH(\d+)_", RegexOptions.IgnoreCase);
        m.Chapter = ch.Success ? int.Parse(ch.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        if (text != null)
        {
          m.Title = text(m.Hash) ?? "";
          m.Description = m.DescriptionHash != 0 ? text(m.DescriptionHash) ?? "" : "";
        }
        catalog.Missions.Add(m);
        catalog._byHash[m.Hash] = m;
        if (index > 0) catalog._byIndex[index] = m;
      }

      // Variants: same title and description as a mission before them in the list, or the same title and no
      // description of their own (it only repeats the title: the prologue's end).
      var first = new Dictionary<string, GtaVIMission>();
      var byTitle = new Dictionary<string, GtaVIMission>();
      foreach (var m in catalog.Missions.OrderBy(m => m.Index))
      {
        if (m.Title.Length == 0) continue;
        string key = m.Title + "\n" + m.Description;
        bool bare = m.Description.Trim().TrimEnd('.', '。').Equals(m.Title, StringComparison.CurrentCultureIgnoreCase);
        if (first.TryGetValue(key, out var main)) m.VariantOf = main;
        else if (bare && byTitle.TryGetValue(m.Title, out var named)) m.VariantOf = named;
        else first[key] = m;
        byTitle.TryAdd(m.Title, m);
      }
      // A mission whose picture names no chapter takes its variant's or the one before it in the list.
      GtaVIMission? before = null;
      foreach (var m in catalog.Missions.OrderBy(m => m.Index))
      {
        if (m.Chapter == 0) m.Chapter = m.VariantOf?.Chapter is int c && c > 0 ? c : before?.Chapter ?? 1;
        before = m;
      }
      // Story missions the list does not have (the story summary shows them; their texts are keyed as the list's).
      foreach (var (id, chapter) in StoryMissionsNotListed)
      {
        if (catalog.ById(id) != null) continue;
        string label = "PROG_" + id + "_DESC_REPLAY";
        var m = new GtaVIMission { Id = id, Hash = Joaat(id), DescriptionLabel = label, DescriptionHash = Joaat(label), Chapter = chapter };
        if (text != null)
        {
          m.Title = text(m.Hash) ?? "";
          m.Description = text(m.DescriptionHash) ?? "";
        }
        catalog.Missions.Add(m);
        catalog._byHash[m.Hash] = m;
      }
      foreach (var (id, chapter) in Chapters)
        if (catalog.ById(id) is GtaVIMission p) p.Chapter = chapter;

      // Story order: the chapters the story summary is known of in its order, their other missions as side missions
      // after them; the other chapters by the list's order.
      foreach (int chapter in catalog.Missions.Select(m => m.Chapter).Distinct().OrderBy(c => c))
      {
        var own = catalog.Missions.Where(m => !m.IsVariant && m.Chapter == chapter).OrderBy(m => m.Index).ToList();
        if (StorySummary.TryGetValue(chapter, out var order))
        {
          foreach (string id in order)
            if (own.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) is GtaVIMission m) catalog.Story.Add(m);
          bool complete = !StorySummaryStartOnly.Contains(chapter);
          foreach (var m in own.Where(m => !catalog.Story.Contains(m)))
          {
            m.IsOptional = complete;
            catalog.Story.Add(m);
          }
        }
        else
        {
          catalog.Story.AddRange(own);
        }
      }
      return catalog;
    }

    public GtaVIMission? ById(string id) => Missions.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The story missions in the order they are played: the story summary's chapters 1 to 3 and the start of chapter
    /// 4, then the other missions of chapters 4 and 5 in the order of the mission list. Ids of the story graph's
    /// content (a few story steps are not in the mission list).
    /// </summary>
    public List<string> StoryOrder()
    {
      var order = new List<string>();
      foreach (var chapter in StorySummary.OrderBy(kv => kv.Key))
        foreach (string id in chapter.Value)
        {
          order.Add(GraphIds.TryGetValue(id, out string? graphId) ? graphId : id);
          if (StepsAfter.TryGetValue(id, out string? step)) order.Add(step);
        }
      foreach (var m in Story.Where(m => m.Chapter >= 4 && !m.IsVariant).OrderBy(m => m.Index))
        if (!order.Contains(m.Id, StringComparer.OrdinalIgnoreCase)) order.Add(m.Id);
      return order;
    }

    /// <summary>Story summary entries whose content has another id in the story graph.</summary>
    private static readonly Dictionary<string, string> GraphIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
      ["robbergetawaydriverprep"] = "COM_ROB_DRIVEPREP",
    };

    /// <summary>
    /// Story steps the story summary does not show but the story needs: the game starts them by itself while they
    /// are open (Building a Life, the safehouse after moving in).
    /// </summary>
    private static readonly Dictionary<string, string> StepsAfter = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
      ["COM_SFH_MVFN"] = "COM_SFH_FLTPK",
    };

    /// <summary>
    /// The story missions of chapters 1 to 3 in the order of the game's story summary (Pause menu, Progress, Story
    /// summary); a chapter's other missions are side missions. Of chapter 4
    /// only its start is known (<see cref="StorySummaryStartOnly"/>). The summary shows the Dubious Provenance
    /// missions as one entry, and two entries of chapter 3 whose mission ids are not known (Kitty Litter labs, the
    /// Zorrusso for Randy).
    /// </summary>
    private static readonly Dictionary<int, string[]> StorySummary = new Dictionary<int, string[]>
    {
      [1] = new[]
      {
        "INT_PROLO", "INT_CHASE", "FT_AMUCO", "FT_KMODSHP", "COM_KBOS_SHOP", "COM_KBOS_COLAT", "COM_KBOS_NEIGHB", "COM_KBOS_RADR",
        "CSC_TRH_CHART", "COM_SFH_MVFN", "INT_PRISO", "INT_BANK", "CTI_PIL_RD_BC_PARENT", "COM_KBOS_PLNDATE", "INT_PLNSH", "BIL_FUN",
        "INT_AIR", "COM_KBOS_CLEAN", "HO_PAR_KEYCO", "BIL_PICK", "BIL_HOUSE", "BIL_WHEEL",
      },
      [2] = new[]
      {
        "MTL_WAKE", "MTL_AMBUL", "FT_MOTEL_SHOP", "MTL_DRIVE", "COM_MECH_INTR", "CTI_MECH_STFC", "MTL_PAIN", "MTL_MONT",
        "HO_PAR_FRINT", "MTL_CONT", "MTL_MUD", "CSC_DRT_CNVY", "BIL_MOTEL",
      },
      [3] = new[]
      {
        "CLB_MEET", "CLB_DEAL", "ROB_VEH", "ANT_INTRO", "ANT_SRCH", "ANT_CHASE", "ANT_RECOV", "ANT_GIVE", "CSC_MOM_FLIP",
        "COM_DEAL_INTR", "COM_DLR_MISS", "robbergetawaydriverprep", "CLB_SCUFF", "COM_CBO_CBINT", "ROB_DRIVE", "BIL_RED",
        "ROB_BOAT_J", "ROB_BANK", "BAN_SETUP", "BAN_RESCU", "CLB_STEAL", "BAN_EXPLO", "BAN_CARTE", "BAN_SAFE", "CLB_VIDEO",
        "CLB_TOWER", "BAN_PKBMB", "BAN_FINAL",
      },
      [4] = new[] { "MNY_HOTEL", "SFH_TAXI", "MNY_CAR", "AIR_TAIL" },
    };

    /// <summary>Chapters of which only the start of the story summary is known: their other missions are not side missions.</summary>
    private static readonly HashSet<int> StorySummaryStartOnly = new HashSet<int> { 4 };

    /// <summary>Story missions of the story summary that missions.meta does not list.</summary>
    private static readonly (string Id, int Chapter)[] StoryMissionsNotListed = { ("MTL_AMBUL", 2) };

    /// <summary>
    /// Chapters where the picture's name does not give the one the story summary has: the prologue's end, Donnie's
    /// Drop (chapter 1, while Donnie lives), Welcome to Vice City (chapter 3's first), Another Life (chapter 4's
    /// second), South Leonida Real Estate (open in a chapter 4 save).
    /// </summary>
    private static readonly (string Id, int Chapter)[] Chapters =
    {
      ("INT_CRED", 1), ("RecoverDropTipShackDonnieAlive", 1), ("RecoverDropTipShackDonnieDeadUnknown", 1), ("CLB_MEET", 3),
      ("SFH_TAXI", 4), ("CSC_MOM_MSEVN", 4),
    };

    /// <summary>The game's one-at-a-time hash of the lower-case text.</summary>
    public static uint Joaat(string s)
    {
      uint h = 0;
      foreach (byte b in Encoding.UTF8.GetBytes(s.ToLowerInvariant()))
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

  /// <summary>
  /// The story's flow flags in a slot save: the code block 0x8496351D holds a list of the flags that are set (each
  /// {flag: hashed name, two numbers}). The story scripts check them (IS_FLOW_FLAG_SET): a mission's flags are named
  /// "flow" + its script + a state ("flowintroprologuecomplete", "flowbankheistfinaleopen"), a chapter's
  /// "flowchapter2" (while it is played) and "flowchapter2complete".
  /// </summary>
  public sealed class SaveFlowFlags
  {
    private const uint FlagBlock = 0x8496351D, FlagList = 0x87FCFC4B, FlagId = 0x964561C1, FlagValueA = 0xC4A17A2D, FlagValueB = 0x75CCD129;

    private readonly JsavBlock _block;
    private readonly JsavNode _list;

    private SaveFlowFlags(JsavBlock block, JsavNode list)
    {
      _block = block;
      _list = list;
    }

    public static SaveFlowFlags? Find(JsavDocument doc)
    {
      foreach (var block in doc.Blocks)
      {
        if (block.IsScript || block.Hash != FlagBlock) continue;
        JsavNode n = block.Root;
        for (int i = 0; i < 2 && n.Kind == JsavKind.Object && n.Members.Count == 1; i++) n = n.Members[0].Value;
        if (n.Get(FlagList) is JsavNode list && list.Kind == JsavKind.Array) return new SaveFlowFlags(block, list);
      }
      return null;
    }

    /// <summary>The flags that are set, in the save's order.</summary>
    public List<uint> Set
    {
      get
      {
        var set = new List<uint>();
        foreach (var e in _list.Items)
          if (e.Get(FlagId) is JsavNode id && id.IsHash(out uint h)) set.Add(h);
        return set;
      }
    }

    public bool IsSet(uint flag) => Set.Contains(flag);

    public bool IsSet(string name) => IsSet(GtaVIMissionCatalog.Joaat(name));

    /// <summary>Sets or clears a flag (a new one is added at the end, as the game appends them).</summary>
    public void Change(uint flag, bool on)
    {
      int at = _list.Items.FindIndex(e => e.Get(FlagId) is JsavNode id && id.IsHash(out uint h) && h == flag);
      if (on && at < 0)
      {
        _list.Items.Add(JsavNode.NewObject((JsavNode.Key(FlagId), JsavNode.NewHash(flag)),
                                           (JsavNode.Key(FlagValueA), JsavNode.NewInteger(0)),
                                           (JsavNode.Key(FlagValueB), JsavNode.NewInteger(0))));
        _block.MarkChanged();
      }
      else if (!on && at >= 0)
      {
        _list.Items.RemoveAt(at);
        _block.MarkChanged();
      }
    }

    public void Change(string name, bool on) => Change(GtaVIMissionCatalog.Joaat(name), on);

    /// <summary>
    /// The chapter the flags say is played: the one whose "flowchapterN" is set, else the one after the last
    /// "flowchapterNcomplete"; 0 (the prologue) when none is set.
    /// </summary>
    public int Chapter
    {
      get
      {
        for (int c = 1; c <= 5; c++) if (IsSet("flowchapter" + c)) return c;
        for (int c = 5; c >= 1; c--) if (IsSet("flowchapter" + c + "complete")) return Math.Min(c + 1, 5);
        return IsSet("flowintroprologuecomplete") ? 1 : 0;
      }
    }
  }

  /// <summary>
  /// The story progress of a slot save, by mission: what is passed and what is next, as its records say. (Where the
  /// game goes on when the save is loaded is the state of the story graph, see <see cref="SaveStoryJump"/>; the story
  /// summary is made from the statistics block 0x0635CBD9.)
  /// </summary>
  public sealed class SaveStoryProgress
  {
    public SaveStoryProgress(SaveGame save, GtaVIMissionCatalog catalog)
    {
      Save = save;
      Catalog = catalog;
      var doc = save.Document ?? throw new InvalidOperationException("The save holds no story blocks.");
      Missions = SaveMissionState.Find(doc) ?? throw new InvalidOperationException("The save holds no mission records.");
      Flags = SaveFlowFlags.Find(doc) ?? throw new InvalidOperationException("The save holds no story flags.");
    }

    public SaveGame Save { get; }
    public GtaVIMissionCatalog Catalog { get; }
    public SaveMissionState Missions { get; }
    public SaveFlowFlags Flags { get; }

    /// <summary>The variants of a mission (the night start, an ending …), in the list's order.</summary>
    public IEnumerable<GtaVIMission> Variants(GtaVIMission mission) =>
      Catalog.Missions.Where(m => m.VariantOf == mission).OrderBy(m => m.Index);

    /// <summary>A mission's progress: the furthest of the mission and its variants (the game records the variant played).</summary>
    public MissionProgress Progress(GtaVIMission mission)
    {
      var p = Missions.Progress(mission);
      foreach (var v in Variants(mission))
      {
        var q = Missions.Progress(v);
        if (q > p) p = q;
      }
      return p;
    }

    /// <summary>The mission the save is named after in the game's load menu (its header).</summary>
    public GtaVIMission? Named => Catalog.ByIndex(Save.MissionIndex) is GtaVIMission m ? m.VariantOf ?? m : null;

    /// <summary>The story missions that are open to play (started or ready), in story order.</summary>
    public List<GtaVIMission> Next => Catalog.Story.Where(m => Progress(m) == MissionProgress.Available).ToList();

    public int PassedCount => Catalog.Story.Count(m => Progress(m) == MissionProgress.Passed);

    /// <summary>
    /// The other missions and activities the mission system has a state for (strangers, side jobs, shops, places …),
    /// those the text database has a title for: (hash, title, passed).
    /// </summary>
    public List<(uint Hash, string Title, bool Passed)> Others(Func<uint, string?> text)
    {
      var list = new List<(uint, string, bool)>();
      foreach (uint h in Missions.AllWithState())
      {
        if (Catalog.ByHash(h) != null || text(h) is not string title || title.Length == 0) continue;
        int bits = Missions.Bits(h);
        list.Add((h, title, (bits & SaveMissionState.BitPassed) != 0 || Missions.Played(h) == 1));
      }
      return list;
    }
  }

  /// <summary>What a slot save records of a mission.</summary>
  public enum MissionProgress
  {
    /// <summary>Nothing recorded: not reached yet.</summary>
    NotReached,
    /// <summary>Started or open to start (the mission system's state has 0x100, not 0x80).</summary>
    Available,
    /// <summary>Passed (0x80 in the mission system's state, or in the scripts' list of played missions).</summary>
    Passed,
  }

  /// <summary>
  /// The missions a slot save records, in the two places it keeps them:
  /// <list type="bullet">
  /// <item>code block 0x940E954D (the mission system): 0x78807D00, the hashes of what it has seen, and 0xE7C7E525,
  /// per mission and activity {0xACEC22BE: hash, 0x56DF0684: state bits}: 0x100 open or started, 0x80 passed, 0x40
  /// set for most;</item>
  /// <item>script block 0x5299E475: 0x7ED0C5AF, the missions the story scripts have recorded, {0xEA0DDFB4: hash or
  /// text, 0x56A4EE91: 1 passed, 2 and 3 other states}.</item>
  /// </list>
  /// The script list is kept in the order of the hashes as signed numbers.
  /// </summary>
  public sealed class SaveMissionState
  {
    private const uint MissionBlock = 0x940E954D, SeenList = 0x78807D00, StateList = 0xE7C7E525, StateHash = 0xACEC22BE, StateBits = 0x56DF0684;
    private const uint ScriptMissionBlock = 0x5299E475, PlayedList = 0x7ED0C5AF, PlayedHash = 0xEA0DDFB4, PlayedState = 0x56A4EE91;
    private const uint CodeWrapper = 0x7A47CB05, ScriptWrapper = 0x24D043F2, ScriptInner = 0x45A134EC;

    public const int BitOpen = 0x100, BitPassed = 0x80, BitSeen = 0x40;

    private readonly JsavNode _states;
    private readonly JsavNode _played;
    private readonly JsavBlock _code, _script;

    private SaveMissionState(JsavBlock code, JsavBlock script, JsavNode states, JsavNode played)
    {
      _code = code;
      _script = script;
      _states = states;
      _played = played;
    }

    /// <summary>Takes back a mission's passed state in both places (for a story moved back before it).</summary>
    public void MarkNotPassed(uint hash)
    {
      foreach (var item in _states.Items)
      {
        if (item.Get(StateHash)?.IsHash(out uint h) != true || h != hash) continue;
        var bits = item.Get(StateBits);
        if (bits != null && int.TryParse(bits.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && (v & BitPassed) != 0)
        {
          bits.SetInteger(v & ~BitPassed);
          _code.MarkChanged();
        }
      }
      int removed = _played.Items.RemoveAll(i => PlayedHashOf(i) == hash);
      if (removed > 0) _script.MarkChanged();
    }

    /// <summary>
    /// Records a mission as passed in both places: the mission system's state gets the passed bit (a new state
    /// {passed, open}), the scripts' list the state 1 (a new entry in the order of the hashes as signed numbers).
    /// </summary>
    public void MarkPassed(uint hash)
    {
      bool found = false;
      foreach (var item in _states.Items)
      {
        if (item.Get(StateHash)?.IsHash(out uint h) != true || h != hash) continue;
        var bits = item.Get(StateBits);
        if (bits != null && int.TryParse(bits.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) bits.SetInteger(v | BitPassed);
        found = true;
      }
      if (!found)
        _states.Items.Add(JsavNode.NewObject((JsavNode.Key(StateHash), JsavNode.NewHash(hash)), (JsavNode.Key(StateBits), JsavNode.NewInteger(BitPassed | BitOpen))));
      _code.MarkChanged();

      int at = _played.Items.FindIndex(i => PlayedHashOf(i) == hash);
      if (at >= 0) _played.Items[at].Get(PlayedState)?.SetInteger(1);
      else
      {
        var entry = JsavNode.NewObject((JsavNode.Key(PlayedHash), JsavNode.NewHash(hash)), (JsavNode.Key(PlayedState), JsavNode.NewInteger(1)));
        int signedHash = unchecked((int)hash);
        int insert = _played.Items.FindIndex(i => unchecked((int)PlayedHashOf(i)) > signedHash);
        _played.Items.Insert(insert < 0 ? _played.Items.Count : insert, entry);
      }
      _script.MarkChanged();
    }

    /// <summary>The mission records of a slot save, or null when it has none.</summary>
    public static SaveMissionState? Find(JsavDocument doc)
    {
      var code = doc.Blocks.FirstOrDefault(b => !b.IsScript && b.Hash == MissionBlock);
      var script = doc.Blocks.FirstOrDefault(b => b.IsScript && b.Hash == ScriptMissionBlock);
      if (code == null || script == null) return null;
      var inner = code.Root.Get(CodeWrapper)?.Get(MissionBlock);
      var seen = inner?.Get(SeenList);
      var states = inner?.Get(StateList);
      var played = script.Root.Get(ScriptWrapper)?.Get(ScriptMissionBlock)?.Get(ScriptInner)?.Get(PlayedList);
      if (seen?.Kind != JsavKind.Array || states?.Kind != JsavKind.Array || played?.Kind != JsavKind.Array) return null;
      return new SaveMissionState(code, script, states, played);
    }

    /// <summary>The mission system's state bits of a mission or activity, or -1 when it has none.</summary>
    public int Bits(uint hash)
    {
      foreach (var item in _states.Items)
        if (item.Get(StateHash)?.IsHash(out uint h) == true && h == hash)
          return int.TryParse(item.Get(StateBits)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;
      return -1;
    }

    /// <summary>The scripts' state of a mission (1 passed), or 0 when they have not recorded it.</summary>
    public int Played(uint hash)
    {
      foreach (var item in _played.Items)
        if (PlayedHashOf(item) == hash)
          return int.TryParse(item.Get(PlayedState)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;
      return 0;
    }

    private static uint PlayedHashOf(JsavNode item)
    {
      var code = item.Get(PlayedHash);
      if (code == null) return 0;
      if (code.IsHash(out uint h)) return h;
      return code.Kind == JsavKind.String ? GtaVIMissionCatalog.Joaat(code.Value) : 0;
    }

    /// <summary>Every hash the mission system has a state for (missions and activities).</summary>
    public IEnumerable<uint> AllWithState()
    {
      foreach (var item in _states.Items)
        if (item.Get(StateHash)?.IsHash(out uint h) == true) yield return h;
    }

    public MissionProgress Progress(GtaVIMission mission)
    {
      int bits = Bits(mission.Hash);
      int played = Played(mission.Hash);
      if ((bits >= 0 && (bits & BitPassed) != 0) || played == 1 || played == 3) return MissionProgress.Passed;
      if (bits >= 0 && (bits & BitOpen) != 0) return MissionProgress.Available;
      return MissionProgress.NotReached;
    }
  }
}
