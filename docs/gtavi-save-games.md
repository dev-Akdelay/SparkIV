# GTA VI save games

SparkIV reads and writes the save games of GTA VI's Xbox Series build ("GTA VI saves" in the main window). This file
describes the format as far as it is known. **Highly experimental:** the game loads saves SparkIV writes, but most of
what is stored is still unnamed. The story's progress is the state of the story graph (see Story graph); SparkIV can
move a save on to a later story mission.

## Containers

The game stores each save as a container of named blobs (the console's save API). Where the Xbox build is run on a
PC, the saves folder holds one folder per container (`<name>~<hash>`) with a folder per version (`v1`, `v2` …): the
blobs as files `0`, `1` … and a `manifest` (u32-length-prefixed UTF-8 strings: container name, display name, the
blob names in file order). The highest version is the current one. SparkIV writes a change as the next version
(`v<n>.new`, renamed when complete) and copies the version before it into its backup folder.

| Container | What it is |
| --- | --- |
| `SARC0015` … | slot saves (story progress), compressed and encrypted |
| `Player` | the player profile, plain |
| `SettingsProfileSettings` | settings, plain JSON |

Each holds two blobs: `Save Game Header` and `Save Game Data`.

## Save Game Header (0x128 bytes)

| Offset | Size | Value |
| --- | --- | --- |
| 0x00 | 4 | 6 (version) |
| 0x04 | 4 | size of the data blob |
| 0x08 | 4 | hash of the whole data blob (`oaat`, seed 0) |
| 0x0C | 4 | hash of this header's fields (below) |
| 0x10 | 8 | time |
| 0x18 | 4 | in a slot save, what the load menu shows: bits 8-15 the mission it names the save after (its `UniqueMissionIndex`, see below), bits 16-24 the completion points, bits 25-31 the story missions passed |
| 0x1C | 4 | 0x170 + stored body size |
| 0x20 | 4 | 0x170 + full body size |
| 0x24 | 0x100 | title, UTF-16 ("(Autom. Speichern) Prolog") |

The header hash is `oaat` chained over +0x10 (8 bytes), +0x24 (0x100), +0x18, +0x1C, +0x20 and +0x08 (4 each),
each part's result seeding the next. The game reads a container only when size, version and this hash match.

`oaat` is the one-at-a-time hash (joaat) over **signed** bytes, finished (`h += h << 3; h ^= h >> 11; h += h << 15`)
at the end of each part.

## Save Game Data

A 0x170-byte header, the body and 32 bytes.

| Offset | Size | Value |
| --- | --- | --- |
| 0x00 | 4 | `ASAV` |
| 0x04 | 4 | 2 |
| 0x08 | 4 | type: 1 slot save, 2 settings, 3 player |
| 0x0C | 4 | flags (3 for a slot save: compressed and sealed) |
| 0x10 | 4 | 0x180 when the body is encrypted and ends in an authentication code; 0 in older builds' slot saves |
| 0x14 | 4 | 0x170 |
| 0x18 | 4 | 0x170 + stored body size (slot saves) |
| 0x1C | 4 | 0x170 + full body size |
| 0x20 | 8 | time |
| 0x28 | 0x100 | title, UTF-16 |
| 0x128 | 0x20 | container name |
| 0x154 | 4 | the same as +0x18 of the header blob |
| 0x158 | 4 | float: the completion in percent when the save was written (the load menu does not read it) |
| 0x15C | 4 | padding byte count of the encrypted body |
| 0x160 | 4 | `oaat` of these 0x170 bytes with this field 0, seed 0x4BF672ED |
| 0x168 | 4 | size of the data blob |

In a slot save the body is LZ4-compressed (block format, no frame), padded to 16 bytes (PKCS#7) and encrypted with
the game's table block cipher (the one of its encrypted archive members: 14 rounds, byte tables, T-tables and a key of
round-key words and final byte tables) in counter mode: the counter is the 128-bit big-endian IV plus the block
number, encrypting and decrypting are the same. The key is record id 0xC3 (tag 3) of the executable's key table, the
IV a constant the save code passes with that id. SparkIV finds the key, the tables and the IV in the user's
`game_scarlett_master.exe` by the code that uses them; nothing of them is shipped.

The last 32 bytes of a slot save are an authentication code over everything before them, made with a key of the
game's key table (id 4) by obfuscated code. SparkIV does not reimplement it: it runs that code from the user's
executable, in a process of its own (`SparkIV gtavi-save-mac <exe> <file>`, used by the window; not listed in the
help). The game checks the code before it decrypts the body.

Slot saves of older builds have 0 at +0x10: their body is the LZ4 block as it is, without padding, encryption or
authentication code (+0x18 is then the size of the whole data blob). SparkIV reads them and writes them back in the
same form. The current build loads them.

The game's load menu shows each slot save as "<mission title> (<completion> %)" from the header's u32 at +0x18 alone:
the title in the game's language from the mission number (not the title text, which is in the language the save was
written in), the completion as points × 100 / ~504, rounded down (the percentages of the possible points values fit
only a total between 502 and 505). A save can be judged in the menu without loading it. Examples: `00 01 0C 02`
(Prologue, 12 points = 2 %, 1 story mission), `00 21 C0 3E` (mission 33, 192 points = 38 %, 31 missions),
`00 44 64 8D` (mission 68, 356 points = 70 %, 70 missions).

## The body of a slot save ("JSAV")

| Offset | Value |
| --- | --- |
| 0x00 | `JSAV`, u32 version (3) |
| 0x08 | u32 number of code blocks, u32 number of script blocks |
| 0x10 | per block: u32 hash, u32 1, u32 0, u32 offset, u32 length |
| aligned to 16 | JSON text |

The JSON text is `{"CodeSaveBlocks":[` the code blocks `],` `"ScriptSaveBlocks":[` the script blocks `]}`, blocks
separated by `,\r\n`, followed by NULs to a multiple of 16; the records point at each block's text. Blocks are
compact JSON. Keys are `"$0x"` and the joaat of a name **as written** (case-sensitive: `PlayerPed`, `Position`); hashed
values are objects `{"$data": "0x1234abcd"}`, usually the joaat of a lower-case name (`int_prolo`, `flowchapter1`).
An object may hold a key more than once. Floats are written with six decimals.

- Code blocks: `{"$0x7A47CB05": {"$<block name>": {...}}}`, 38 in a slot save (game clock, player ped, vehicles,
  zones, stats, unlocks …).
- Script blocks: `{"$0x24D043F2": {"$<block name>": {"$0x45A134EC": {...}}}}`, 44 in a slot save.

Known so far (the names of most keys are not):

| Block | Content |
| --- | --- |
| code `0x765FB4E3` | game clock: hour `0xC8893D05`, minute `0xFB8C5018`, second `0xAE65D6CB`, day `0xDBCB068B`, month `0xBB64A995`, year `0x9EBBBABF` (2019) |
| code `PlayerPed` | the player: `Position` (x, y, z) and values not named yet |
| code `0x940E954D` | the mission system: `0x78807D00` the hashes of missions and activities it has seen; `0xE7C7E525` per mission or activity `{0xACEC22BE: hash, 0x56DF0684: state bits}` (0x100 open or started, 0x80 passed, 0x40 set for most); `0x713B0597` bit arrays of some |
| script `0x5299E475` | list `0x7ED0C5AF`: one entry per mission, tip or event played, `0xEA0DDFB4` its code (`int_prolo`, `mtl_drive`, `rob_bank` …; a string or a hash) and `0x56A4EE91` a state (1 passed, 2 and 3 other states); sorted by the hash as a signed number |
| code `0x0635CBD9` | statistics (large int arrays); the game's story summary (pause menu, Progress) is made from it |
| script `0x24D043F2/0xD9851844` | the state of the story graph (see Story graph): head `0x34A340F1` {name `0xE30A73B2` = the graph's name hash, version `0x53149A19` = 4099}; `0xAABFE8DB` the active nodes `{0xE30A73B2: node id, 0xFD24CF9C: state, 0x7C27F103: flags}` (24 in the Prologue, hundreds later); `0xE528EDB8` nodes done `{0xE30A73B2: node id}`; both sorted by the id as a signed number; `0x93206268` content GUIDs |
| script `0x24D043F2/0xC99F0815` | `0xD1537274` {`0xAA203BC7` the content GUID of the last mission, `0x3E00C071` the mission the game starts again on load}: set in a save made at a mission's start, zero in free roam |

## Story flags

The story's progress is kept largely in **flow flags**: code block `0x8496351D` holds a list `0x87FCFC4B` of the flags
that are set, each `{"$0x964561C1": {"$data": <flag>}, "$0xC4A17A2D": <number>, "$0x75CCD129": <number>}` (the numbers are
0 for most flags). The story scripts check them with `IS_FLOW_FLAG_SET` (3,590 checks of 672 flags in the story
scripts). Their names are "flow" + a mission's script + a state, or a chapter:

- `flowintroprologuecomplete`, `flowrobberboatchasecomplete`, `flowbankheistfinaleopen`, `flowairportheistfinaleready`,
  `flowairportheistdatahackfailed` …
- `flowchapter1`, `flowchapter2complete` …

The Prologue autosave has 19 flags set, among them `flowintroprologuecomplete` and `flowchapter1`. A later save
("Acelera, ataca y atraca", with `flowchapter1complete`) has 216 flags and 69 mission entries, a still later one
("Company Cars", with `flowchapter2complete` and `flowchapter3complete`) 366 flags and 167 entries. Flags are also
cleared on the way (9 of the Prologue's are gone later). SparkIV's "Story
flags (expert)" tab lists the mission and chapter flags it knows by name and those a save holds, and sets or clears
them. Setting a mission's "complete" flag marks it done for the scripts that check that flag; it does not move the
story on (see Missions).

Mission scripts name their mission code in their description (method 12 of the mission class: script layout, script
name, intro, outro, the code such as `int_prolo`, the audio code such as `int_proloau`).

## Missions

The game's mission list is `common.rpf\data\missions.meta` (XML, `CMissions`): 145 missions, each with
`UniqueMissionIndex` (what the save headers name), `MissionId` (`INT_PROLO`, `CSC_DRT_CNVY`), the label of its
description (`PROG_INT_PROLO_DESC_REPLAY`) and the picture of the load menu (`GRID_SML_L_CH1_INT_PROLO`, whose `CHn`
is the chapter). The texts are in `data.rpf\data\lang\<language>_final.rpf\global.zldbmt`: a mission's title under the
joaat of its id, its description under the joaat of the label. 34 entries are variants of a mission (a start by day
or at night, an ending for one character) with the same title and description; saves record the variant played.

The chapter flags follow the chapters: while chapter N is played `flowchapterN` is set and `flowchapter1complete` up
to `flowchapter(N-1)complete` (the prologue's missions are in chapter 1; `flowintroprologuecomplete` once it is
done). A mission is passed when the mission system's state has 0x80 or the scripts' list has state 1; open when the
state has 0x100 without 0x80.

The game's story summary (pause menu, Progress, Story summary) lists each chapter's story missions in order: chapter 1
has 22 (Prologue to Discharge Time), chapter 2 13 (What's in the Bag? to Checking Out, with Ambulance Chaser,
`MTL_AMBUL`, which missions.meta does not list), chapter 3 26 (Welcome to Vice City to The Cartel Heist; the Dubious
Provenance missions are one entry). The list's other missions of these chapters are side missions (Play Nurse,
Overnight Charges, Behind on Payments, Randy's cars …). Some story missions (`CTI_…`: Clean Up After Donnie, Daily
Driver) are in the summary but in neither mission record.

Besides the story missions the mission system keeps a state for many other things: strangers, side jobs, shops,
places, shooting ranges. Their titles are in the text database under the joaat of their code too (59 mission codes of
the story scripts have a title there that missions.meta does not list).

Where the game goes on when a save is loaded is not decided by the mission records, the flow flags and the headers:
it is the state of the story graph (script block `0xD9851844`, see Story graph). A save made at a mission's start
(script block `0xC99F0815` names the mission) starts that mission again whatever its graph says: the world events'
block (code `0x749DFFA7`) keeps it in `0x948AEE30`, a list of 64-bit ids of what is under way (two in such a save);
without that list the game does not start it again. The story summary follows the statistics block `0x0635CBD9`.

SparkIV's "Story" tab lists the missions by chapter with their state, title and description, read from the user's
game in the language chosen: chapters 1 to 3 and the start of chapter 4 in the order of the story summary, the rest in
the order of missions.meta; a story mission that the save does not record, before one that is done, is shown done; a
mission whose node is active in the story graph is shown as next. Below them the other missions and activities the
save has a state for, by their titles.

## Story graph

The story is a graph of 13,339 nodes: `pack\story000\story000.rpf\levels\americas\script_data.rpf\flow_core.zmt`
(table-form metadata; a pointer's block is in bits 0-11, its offset from bit 20 of the whole 64-bit value). Its root:

- `+0x00` header {u32 name `0x5B5EEFFE`, u32 version 4099, …}: the pair the save's graph block repeats.
- `+0x20` `nodeData`: {u32 groups (1024), u32 count, pointer} to a hash table of 16-slot groups, 0x410 bytes each: 16
  control bytes (0x80 = empty), then 16 entries of 0x40 bytes: u32 node id, u64 node type, the connections
  {u64, pointer, u16 count} (entries of 0x28 bytes: u64 key, the nodes it activates {u32 count, u32, pointer}, the
  nodes it deactivates {same}), u32, the conditions {u32 count, u32, pointer} (u64 condition types).
- `+0x30` node parameters: 14 maps of 0x18 bytes, one per value type (u32, hash, …, GUID at the sixth), each
  parameter -> (node -> value). `0x6B2D33C9` is the flag a mission node sets when it is done
  (`flowintroplaneshepherdcomplete`), `0x6E4A88BF` a flag of flag nodes, `contentid` a node's content GUID.
- `+0x180` condition parameters: the same, keyed by (node << 32 | condition index).

Connection keys are joaat names: `Continue`, `Completed`, `Pass`, `Fail`, `Activated` and `Unlocked` (they fire when
the node becomes active), `option1`/`option2` (outcomes, choices), `received` (when a message comes) and `read`. Some
node types: missions (`Completed`, or `option1`/`option2` for missions with two outcomes), waits with conditions (time
passed, time of day, the character played, a flag set …), nodes that wait for all nodes that lead to them, nodes that
set a flag, and branches on a flag.

A node's content id is found in the content records of
`pack\story000\story000_script.rpf\levels\americas\script\scriptdatb_final.rpf` (one .zdatb): {GUID, u32 joaat of the
content's name, u32 kind}. For story missions (kind `0x303B6E25`) the name is the mission id (`INT_CHASE`,
`BAN_EXPLO`, …); other kinds are activities, discoverables, secrets, puzzles, hangouts, contacts …

Moving a save on to a later story mission: SparkIV plays the graph on from the save's state. The story missions
before the target are passed in the story's order (each as soon as the story allows it), the waits, calls and messages
between them are taken, nodes that pass at once run, and what the story opens on the way stays open (side content is
not played). Written are the graph's state, the flags set on the way, the missions passed (mission records), an empty
`0xC99F0815` (and, for a save made at a mission's start, an empty `0x948AEE30` of the world events) and the load
menu's mission. One story step is not in the story summary but needed: Building a Life (`COM_SFH_FLTPK`, after
moving in); left open, the game starts it by itself. The game takes such a save: it offers the target mission (or starts it, when
the story starts it by itself), and its own next save has the story where it was put. Not given: the rewards of the
missions passed this way. Not reached yet: the end of the story, where a choice made in a mission decides the way.

A mission the save has played already is reached from the story's start (the node no other node leads to; played on
from there the graph comes to the Prologue save's state): then the story's own flags (those the graph sets or tests,
and the chapter flags) and the mission records of the missions from the target on are taken back. SparkIV's "Play a
mission" tab lists the story missions; the one chosen becomes the next mission of a new save.
