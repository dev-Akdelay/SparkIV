# GTA VI name tables

This folder holds every known plain text for the hashes that GTA VI stores in place of names. Each row records where
the text came from and how well it is backed up. These tables are the master copy. The lists SparkIV ships are
generated from them.

**Not in the repository:** the file name tables (`files/*.tsv`, about 170 MB) and the copy of OpenVI-CE's
GTA6-StringsDatabase they draw on are kept by the maintainer only; OpenVI-CE's names are used with their written
permission, which doesn't cover mirroring their database. The repository carries what SparkIV ships: the compiled file
name database `src/SparkIV/Data/GTAVI.names.tsv.br`, so every build shows the names. OpenVI-CE's notice and licence
are in `licenses/`. The tools below are kept locally too.

```
dotnet run --project tools/re/names/NamesTool -- verify     # recompute every hash, report mismatches
dotnet run --project tools/re/names/NamesTool -- export     # write src/SparkIV/Data/GTAVI.names.tsv.br and GTAVI.script_names.txt
```

All files are UTF-8, tab-separated, with one header line. Texts never contain tabs.

## Status

| Status | Meaning |
|---|---|
| `confirmed` | The hash matches, **and** the text itself occurs in the game files: executable strings, strings inside the archives (metadata, anim dictionaries, conversations) or a verified file name. |
| `verified` | Files: the 64-bit hash matches, but the text was not found as a string in the game data. With 64 bits a chance match is practically impossible, so the path is right in lower case. Strings: a text value of the parsed-data files, whose 32-bit joaat **and** 64-bit hash (the value the file stores beside it, MurmurHash3 x64 low 64 of the lower-case text) both match (evidence `hash32,hash64`). |
| `likely` | Files: the hash matches, but the only source is the GTA6-StringsDatabase (`openvice`), which appears to contain many brute-forced names. Such a name is still better than none, so it ranks one level below `verified`. Exception: an `.awc` bank whose own name starts at least 3 verified track names inside it is raised to `verified` (evidence `content:track-names:N`); the tracks' hashes test the name independently. Strings: the 32-bit hash matches and the text is not in the game data; it fits the context, a second source confirms it, or it comes from an identifier list. A chance match is possible but rare. |
| `guess` | (strings only) The 32-bit hash matches, but the text came from a wide search (word combinations, GPU brute force) or only from the GTA6-StringsDatabase. It may be a chance collision. |

A name that only the GTA6-StringsDatabase lists gets one level less trust (`tools/re/names/lower_openvice_trust.py`).
If the game data confirms it, or a second source also lists it, it keeps its normal level.
| `mismatch` | A source gave this text, but its hash does not match. The name is wrong. There are none at the moment. |
| `unnamed` | (files only) No text is known yet. `note` gives the type from the resource header (`type:zmap`). |

The **extension** of a file is not part of its hash, except `.xml` and a few unrecognised extensions, which are kept.
`evidence` therefore says where the extension came from:

- `ext:type`: from the resource header
- `ext:list`: from the name list
- `ext:name`: from the name itself

**In SparkIV** names are shown plain. With Settings → Names → *Mark names that are not confirmed* (off by default),
`likely` names show in yellow and `guess` names in yellow italics, with a legend and a tooltip.

## files/*.tsv

The tables are split by top-level archive, and further by archive path, so that each stays below 40 MB.

| Column | Contents |
|---|---|
| `hash` | 64-bit member hash (hex): MurmurHash3 x64-128, seed 0, low 64 bits, of the lower-case path relative to its immediate archive, without the extension |
| `path` | that path, `/` separators, with extension. Lower case, unless a game file writes the name with capitals: then that spelling is kept (`sfx/Core.Dispatch.Dispatch_central.rpf` from audio.rpf's `core.metadata.rpf/config/packlist_rel.txt`). The hash is always over the lower-case form. |
| `status` | see above |
| `sources` | ids from `sources.tsv` that list this name. Two or more ids mean independent confirmation. |
| `evidence` | `game:audio-metadata` (`.awc` banks) = the sounds chunk names this bank as joaat("<sfx pack>/<bank>"), a second hash independent of the path hash; such a name is at least `verified` (`tools/re/names/confirm_banks_from_sounds.py`). `game:script-namecode` (`.zscript`) = the program header stores joaat(script name) at `+0x10`, and it matches. `game:script-joaat` = the story scripts pass joaat(name) as a constant (waypoint recordings: `TASK::REQUEST_WAYPOINT_RECORDING` and related natives with "mission/route"; anim scenes: the full `scripted@…` name), a second hash independent of the path hash. `derived:numbered-sibling` = a numbered sibling of such a name (`…path1` next to `…path3`), backed by the 64-bit hash only. `game:wave-banks` = the game's wave bank list names it as `<pack>\<bank>` (`.awc` banks: the file is `<bank>.awc`; the language archives' `.zldbmt` files are named after the `CORE.SPEECH.PED` voice banks). The list is table B of `sounds_common.dat166.rel`, `speech2_common.dat18.rel` and `speechsfx_common.dat18.rel` (count, offsets, strings), stored encrypted in the files (2026-12-04). SparkIV also reads it at run time (`RageLib/GtaVI/Audio/WaveBankNames.cs`, keys from the user's executable, Xbox or PS5) and adds the names it gives when the game's audio archive is opened, so new banks of a later build get names without a new list. `hash64` = hash recomputed by SparkIV. `game:exe`, `game:archives`, `game:conversations`, `game:audio`, `game:speech` = the text (full path or file name) occurs in that part of the game data. `ext:*` see above. |
| `archive` | the first archive the member is in (path from the game folder) |
| `count` | in how many archives a member with this hash is (identical paths share a hash) |
| `note` | e.g. `method:pattern` for the way SparkIV research found the name; `candidates:` if sources disagree; `listed:<archive path>` = a plain-text list in the game data names it (set by `tools/re/names/confirm_from_list.py`); `wavebank:<pack>\<bank>` = the entry of the game's wave bank list, in the game's spelling (the path itself stays lower case) |

## strings.tsv

32-bit joaat hashes from the scripts.

| Column | Contents |
|---|---|
| `hash` | joaat (hex) |
| `kind` | `literal` = hashed string constant (joaat of the text as written, usually lower case). `name` = method / parameter name (joaat, case-sensitive). `type` = class name: the hashed full name includes a namespace that is not known, so the hash cannot be recomputed from `text` (`hash32:inverse`). |
| `text` | the plain text |
| `status`, `sources` | see above |
| `evidence` | `hash32`, the `game:*` tags as for files, and `game:file-name` (the text is a verified file name), `game:save-key` (the hash is a key in a save game's JSON blocks, see [docs/gtavi-save-games.md](../../../docs/gtavi-save-games.md)), `game:flow-flag` (the hash is a flow flag the story scripts check with IS_FLOW_FLAG_SET, or one set in a save), `game:missions-meta` (a mission id or its description label in the game's mission list, `common.rpf\data\missions.meta`: the id's joaat is how saves record the mission and the key of its title in the text database, the label's the key of its description) |
| `uses` | how often the constant occurs in the story scripts (literals) |
| `note` | `method:` how it was found (`name-list` = taken from a source's identifier list; `parser-list` = a name of GTA6_NameLists' parser name list whose hash is a save key; `gpu-wordlist` = a GPU search over word lists, with control runs on random hashes; `file-text` = the text stands in a game file as it is); `earlier marked sure` = an older list called it sure, but no game string backs it up; `zasd:N` = the hash occurs N times in the anim script data (`.zasd`, bone names of vehicle parts); `parseddata:<roles>:N` = a node, parameter or value name of the parsed-data files (`parseddata_final.rpf`, shop and location setups), N uses; `method:hash-pair` = confirmed by both hashes of a parsed-data value (see `verified`); `method:context` = a node or parameter name that fits its role |

## audio.tsv

Names of audio streams (the tracks in an `.awc` bank). A stream id is `joaat(lower-case name) & 0x1FFFFFFF` (29 bits).
Names are written in upper case, as the game's tools write them (`GROWL_01`).

| Column | Contents |
|---|---|
| `hash` | the 29-bit stream id (hex) |
| `text` | the name |
| `status` | `likely`: the name is also in the RDR2 track lists (`rdr2-audiotracks`), or starts with the bank's own name (`CRICKETS_FOREST_B_08` in `crickets_forest_b.awc`). `guess`: only the family rule backs it up. |
| `evidence` | `hash29`; `family:N` = N streams of one bank share the stem; `rdr2-name`; `rdr2-bank` = the RDR2 bank of the same name lists this name; `bank-name`; `listened@game:archive/bank` = someone listened to the stream in that game's bank and the sound fits the name (details in `note`); `stem-state` = all streams of the family undo to one inner joaat state and the stem hashes to exactly it; `content:bank-family` = raised to `verified` by `tools/re/names/verify_by_content.py`; `doubt:family-artifact` = the hash matches, but the stream belongs to a larger numbered family whose other members do not fit the stem (a joaat state collision), so the name is probably wrong and stays `guess`; `shared-banks:N` = the stream id is in N banks (a shared id is a shared name: about 5 of the 70,000 non-dispatch ids would share one by chance); `game:audio-metadata` = the stem is also a string in the audio metadata (`audio.rpf/sfx/core.metadata.rpf`); `wave32` = a sound (type 12 object of `config/sounds_common.dat166.rel`) plays this stream id and stores all 32 bits of joaat(name), which match (a chance 29-bit name passes 1 time in 8); `doubt:wave32` = the stored 32 bits differ, so the name is wrong (status `mismatch`, not shipped; `tools/re/names/check_wave32.py`) |
| status rule | `verified` for audio: a bank-prefixed stem (`bank-name`) explaining a family of at least 3 streams. Such a stem would have to hit the family's 32-bit inner state by chance. Everything else is at most `likely`, however well it sounds. |
| `bank` | the first GTA VI bank (archive path from the game folder / awc) where the name was found. Evidence from another game names its game and archive itself (`listened@rdr2:…`). |
| `count` | in how many banks it was found |

How the names were found: stems come from the RDR2 track names and their words, plus the bank's own name, combined
with suffixes (`_01` … `_60`, `_A`, `_L`, `_LOOP`, …). A name is only taken when its stem matches at least two streams
of the same bank (three in banks with more than 300 streams), or when the RDR2 bank of the same name lists it.

Shared stems (`tools/re/names/add_shared_stems.py`, method `shared-family+gpu-stem`): ids that several banks share
(BITE_01 in alligator, caiman, crocodile, cow, dog.utility) are grouped into numbered families by undoing joaat's
finalisation and the digits, and the families' stems are searched on the GPU. Its docstring lists the searches, their
expected chance hits and the rule for taking a stem.

joaat runs from left to right. A stem whose 32-bit state matches that of a real stem therefore matches all of its
suffixes at once, so a family adds little certainty. A control run with every word reversed gave about 180 chance names
outside the RDR2 lists (2.6 %). That is why only RDR2-listed and bank-prefixed names are `likely`. Word pairs and the
game-data identifiers were tried, but they raised the control run as much as the real one, so they were left out.

## banks.tsv

The Core.Score bank list (`audio.rpf` member `00004`, the mission music). The bank list in the audio configuration
(`audioconfig_common`, object `DB84788C`, records `{container, size, size, flags, pack id, type}`) names each bank by its
container hash joaat("core.score/" + bank) and links it to the bank's file. Every bank name is also the file name:
`<bank>.awc` in `files/audio.tsv`. So this table holds nothing the file table lacks except the list order, the
container and the listening notes.

History: until 2026-12-04 the pack name was unknown. An inner joaat state (`06105d51`) had been recovered from 9 names,
and 36 banks were named by the part after `music_moments_various_os_` only. That state is the one after
`core.score/music_moments_various_os_`, with the `_` standing in for the `/`. Since the game's wave bank list named every
file (`game:wave-banks`), all 243 containers check out as joaat("core.score/" + file name without `.awc`). 34 of the 36
earlier names were these tails; the 2 `guess` names from the GPU search were chance collisions (`note`).

| Column | Contents |
|---|---|
| `hash` | the container: joaat continued from `state` over "/" + bank (hex), = joaat("core.score/" + bank) |
| `bank` | the bank name = the file name without `.awc`, lower case |
| `status` | `confirmed`: the 32-bit container matches and the name is in the game's wave bank list, with the 64-bit hash of the bank's file matching too |
| `sources`, `evidence` | as above |
| `pack`, `state` | the bank list's pack id (`5c5c88c5`) and the inner joaat state after "core.score" (`16b045aa`) |
| `list_pos` | position in the bank list (0-242) |
| `file` | the 64-bit member hash of the bank's file in `archive` |
| `note` | `method:` how the name was found; `earlier name` / `earlier guess` = what this table held before 2026-12-04; `listened:` what the music is, where someone identified it by ear |

`verify` recomputes the containers. SparkIV does not ship this table yet.

## shaders.tsv

Names of the shaders that drawables use (`.zdr`, `.zdd`, `.zft` and the PS5's `.p*`). The shader stores joaat of
its name. `tools/re/names/shader_names.py` hashes every string of the game's shader databases (`shaders.rpf`:
`sga_xbsx_final.fxdb`, PS5 `sga_ps5_final.fxdb`) against the hashes in a sample of drawables. Every row is
`confirmed`, because the text is a string of the shader database itself.

| Column | Contents |
|---|---|
| `hash` | joaat of the name (hex) |
| `name` | the shader name, lower case (`standard_decal_blend`) |
| `status`, `sources` | `confirmed`, `sparkiv` |
| `evidence` | `hash32,game:shaders` |
| `uses` | how often the sample's drawables use it |

SparkIV ships it as `Data\GTAVI.shaders.tsv` (`Rpf9ShaderNames`). The model viewer shows the names, and draws
`*decal*`, `*alpha*` and `*glass*` shaders see-through, `*cutout*` cut out, and `*emissive*` glowing.

## natives.json

Names of script natives (namespace → `"0xHASH"` → `name`, `confidence`, `comment`). The hash is the 64-bit native hash
of this game build; the name is not a hash of it, so every name rests on evidence, which `comment` records (`Source:`
for names from a SparkIV tool). `confidence` is `confirmed` (seen working in the game), `likely` or `guess`, shown
the same way as for other names. Written by `tools/re/gtavi_script/usage/ship_natives.py` from a working
`natives.json`; SparkIV ships it as `Data\GTAVI.natives.json`.

## Adding names

1. Add or change rows. Set `sources` to your id, and add a row to `sources.tsv` for a new source.
2. Run `verify`. It recomputes the hashes, and a wrong hash shows up there.
3. Run `export`, so that SparkIV uses the new names.

Plausibility checks can use `count`, the sibling names in the same archive, and the `ext:` evidence.
