# GTA VI RPF9 file names

Status as of 2026-11-28. This document covers how unnamed RPF9 members get names in SparkIV.

## Overview

| | Count |
|---|---|
| Members in all archives | 1,255,040 |
| Unnamed members before this work (file_list.tsv) | 454,221 (430,552 unique hashes) |
| Resolved by our own corpora and patterns | 10,127 |
| Resolved after adding the GTA6-StringsDatabase (OpenVI-CE) | 416,653 of 430,552 (96.8 %) |
| Still unnamed | 13,899 unique hashes |

## Name tables with sources and status (2026-11-28)

Every known name now lives in `data/names/gtavi/` (see its README). The tables are the master copy, and SparkIV's
shipped lists are generated from them with `tools/re/names/NamesTool` (`verify`, `export`).

| Table | Rows | Status |
|---|---|---|
| `files/*.tsv` (64-bit member hashes) | 1,015,628 | confirmed 343,198 · verified 254,781 · likely 403,750 · unnamed 13,899 |
| `strings.tsv` (32-bit script hashes) | 70,373 | literals: confirmed 19,015 · likely 696 · guess 50,234; names/types: 378 confirmed or likely |
| `audio.tsv` (29-bit audio stream ids) | 2,972 | likely 2,069 · guess 903 |

- **confirmed:** the text also occurs as a string in the game data. The checked sources are the exe strings, strings
  harvested from all archives, conversation metadata and audio/speech names. A verified file name counts too.
- **verified:** the 64-bit hash matches.
- **likely / guess:** see the README.
- **OpenVI-CE trust.** The GTA6-StringsDatabase appears to contain many brute-forced names. A name that only it lists
  ranks one level lower: files become likely instead of verified, strings become guess instead of likely
  (`tools/re/names/lower_openvice_trust.py`).
- **Sources:** `namelists` (GTA6_NameLists, PB07), `openvice` (OpenVI-CE team, permission i64_re), `sparkiv`, and
  `rdr2-audiotracks` (RAGE-StringsDatabase). Two or more sources mean independent confirmation.
- **Double extensions.** 68,857 names had an extension hashed into them (`african_collared_dove.awc`) plus the file
  list's placeholder type `.bin`, which was appended. `tools/re/names/fix_double_ext.py` drops the placeholder when
  the hash only matches without it. SparkIV no longer appends a hint to a name that already ends in the extension its
  content proves.
- **SparkIV status display.** The status shows in the file's long detail line, for example
  `name verified: the 64-bit path hash matches`.
- **Speed.** With the shipped list present, SparkIV no longer searches the exe and every archive for names; that
  took minutes on the first start after an update. Opening the first archive now takes about 0.8 s (1.5 s with a
  cold cache).

## Audio stream names

- **Id rule.** AWC stream ids are `joaat(lower-case name) & 0x1FFFFFFF`, and the names are written in upper case
  (`GROWL_01`).
- **How they were found.** The RDR2 track lists of the RAGE-StringsDatabase give the stems and words (many animal and
  prop sounds are the same in both games). The bank's own name is used as a prefix. Suffixes are `_01` … `_60`,
  `_A`, `_LOOP` and so on. A name is accepted only when at least two streams of one bank share its stem.
- **Control run.** It reverses every word, so the results cannot be real names. joaat's left-to-right state means a
  stem colliding with a real one matches every suffix at once, so word pairs and game-data identifiers raised the
  control run as much as the real one. They were dropped.
- **Result.** 3,645 banks in audio.rpf and the packs, without speech, music or radio, hold 1,146,739 streams.
  7,076 stream names were found (2,972 distinct hashes); the parts of dotted bank names count as prefixes and RDR2
  banks too (`dog.rottweiler` → `ROTTWEILER`). Example: alligator.awc gets 28 of 72 names (ANGRY, GROWL,
  ON_FIRE, PAIN_DEATH, SNORT).
- **Shared stems (2026-11-28).** 1,647 unnamed ids occur in two or more banks outside the dispatch packs (about 5
  would by chance), so each is a name several banks share. Undoing joaat's finalisation and the trailing digits groups
  them into 192 numbered families. joaat adds a character before mixing (`step(X, '1') == step(X + 1, '0')`), so each
  family also fits shifted digits; every alias whose numbers start at 0 or 1 is a target. The GPU then searched the
  stems: one word (0.01 chance hits, 9 found), two words (3.9 expected, 30 found), and per domain (dog, bird, cloth …)
  with that domain's families and a small sound vocabulary. A hit explains a whole family either way, so only stems
  made of plain words that fit the banks were taken: `WHINE_SAD`, `GROWL_ATTACK`, `BARREL_ROLL` (crocodiles),
  `FLIGHT` (birds), `CREAK_ONESHOT` (chairs), `ENGINE_IDLE` / `EXHAUST_IDLE` / `START_UP` / `SHUT_DOWN` (engines),
  `FOLEY_HAND_GRAB` / `FOLEY_HAND_RELEASE`. Result: 791 new names (773 likely, 4 verified, 14 guess); named streams
  outside dispatch went from 7,209 to 10,869 of 80,216 (animals 53 % → 77 %, macaw.awc completely). Script:
  `tools/re/names/add_shared_stems.py`. Note: gpujoaat hashes words as written, so word lists must be lower case.
- **Audio metadata.** `audio.rpf/sfx/core.metadata.rpf` holds `config/packlist_rel.txt` (the 102 sound archive names,
  with capitals), `config/chunklist.txt` (the metadata chunks: sounds, game objects, speech, curves, music …) and 16
  more files, now all named (`verified`). The pattern is `config/<chunk name from chunklist.txt>.dat<version>.rel`
  (exe: `%s%s/config/%s.dat`, `%s%u%s.nametable`): `sounds_common.dat166.rel` (15 MB), `game_common.dat581.rel`
  (19 MB), `music_common.dat86.rel`, `speech2_common.dat18.rel`, `curves_common.dat25.rel`, `dynamix_common.dat61.rel`,
  `categories_common.dat41.rel`, `optamp_common.dat20.rel`, `audioconfig(_common).dat26.rel`, the four speech
  `*.dat18.rel`, `sounds.dat166.rel`, and two name tables `audioconfig(_common).dat26.rel.nametable` (plain object
  names: `driverSettings_*`, wave slots such as `AMB_STREAM_BED_01`, each ending with a zero byte; SparkIV shows them
  in the text viewer, one per line, `NameTableViewer`). The number is the metadata version (GTA V had
  `sounds.dat54.rel`).
- **The format** is written up in `docs/GtaVI/XboxSeries/formats/audio-rel.md`; the notes below are the research log.
- **.rel layout** (`RageLib.GtaVI.Audio.RelFile`, viewer `RelViewer`): u32 version, u32 data length, the objects
  (each starts with a type byte), table A (u32 length, u32 groups, groups × (first, count), then the hashes; only
  sounds: 592 groups, game objects: 2,040), table B (u32 length + bytes, not decoded), the index (u32 count, count ×
  (u32 joaat of the lower-case object name, u32 offset into the data)), then further tables (not decoded). The
  index keys match all 238 and 4,543 names of the two name tables. Objects: sounds 241,999 (70 types), game objects
  115,183 (225), music 86,715, speech2 25,214, speechsfx 33,217, curves 6,471, dynamix 4,920, audioconfig_common
  4,543, optamp 3,016, audioconfig 238, categories 168. In the sounds, type 12 holds a stream id at byte 6 (16,213 of
  41,278 objects hit an id of the game; 66 in a random control), type 16 at byte 8, type 69 at byte 9; the viewer
  lists a track only from a type and position where at least three different named tracks occur.
- **Sound objects** (`RelSounds`): after the type byte, a group mask; one flag byte per set group; one field per set
  flag bit with a fixed size per (group, bit). The sizes were solved from type 12 objects whose stream id follows the
  header (19,850 of 20,305 agree) and from types with one dominant payload length; 98 % of the objects now decode.
  Seven types (49, 53, 54, 57, 64, 68, 69) have no such header. Child sounds are referred to by object number
  (place in data order). Type 12 = u32 container joaat("<sfx pack>/<bank>"), u32 wave joaat(track name) (all 32 bits),
  u16, u8 n + n object numbers; type 6 = three object numbers; types 7, 14, 24 = child lists. Game objects and audio
  config start with u8 type, u24 name offset (byte offset in the .nametable; all 238 / 4,543 match), u32 flags;
  music, curves, categories, dynamix and optamp with u8 type, u32 flags; the speech chunks have neither.
- **Groups (type 255)** in game objects, music and dynamix: u8 type (+ u24 name offset in game objects), u32 n,
  n × (u32 name hash, u32 data offset), keys ascending, 8 bytes at the end. Every offset is the offset of the object
  with that key (114,895 + 84,110 + 4,887 entries, no exception); the 274 groups of the game objects hold practically
  all 115,183 objects. Game objects also refer to each other by name hash, mostly in the first field (byte 8: types
  42, 18, 17, 250, 230, 251 in almost every object), and to categories.
- **Sound types with a flags header**: 49, 53, 54, 57, 64, 68, 69 start with u8 type, u32 flags like the other chunks.
  49 is a named set (u16 n, n × (u32 name hash, u32 object number, u32 value); the size always fits; 3,157 entry
  names), 54 stores its own name hash at byte 5 (all 2,557), 69 holds bank + track at bytes 5 / 9.
- **Speech chunks** (`speech2_common`, `speechsfx_common`, …, version 18): no type byte + flags header; the index keys
  include voices (joaat of `jason`, `lucia`, `tommy`, `arlo_williams`, `vofx_nonverbal_male`), but only 8 of 25,214
  keys resolve with the known names. Voice objects: u32 n, n × (u32 context hash, u16 id, u16 variations), u32 0
  (size = 8 + 8n): 889 voices in speech2 with 8,039 contexts and 427,933 variations (`jason` has 64 contexts, all
  with id 1012; `lucia` 26 with id 1013). The context hashes are not joaat of plain words (a word-pair search stayed
  at chance level), so the speech stream names cannot be built from them yet.
- **Names from the sounds.** 3,047 known bank names match a container hash (2,970 raised from likely to verified,
  `confirm_banks_from_sounds.py`); 164 unnamed banks have one, and a GPU search checked against the 64-bit path hash
  named prop banks such as `p0107_metal_trolley_shopping.awc`. The full 32-bit wave hashes confirmed 755 track names
  and showed 13 to be wrong (`check_wave32.py`). No other archive has members with this pattern. Matched against the stream ids, the strings in
  these files only gave `BITE`, `MOO` and `SHAKE` above chance.
- **Dispatch.** 1,066,523 of the 1,146,739 streams are in `core.dispatch.dispatch_central` (512 banks named `0`–`1ff`)
  and `dispatch_heli`: 2–5 s mono Opus lines without lip-sync data. None of the candidate sources names them yet;
  `data.rpf/data/audio/police_scanner_dispatch_01.zmt` holds the text of scanner lines and may help later.
- **In SparkIV.** The list ships as `Data\GTAVI.awc_names.tsv`. `AwcNames` applies it before the speech names, and a
  name keeps its status (likely / guess) as data.

## Marking names that are not confirmed (UI)

- Names are shown plain. With **Settings → Names → Mark names that are not confirmed** (on by default) the UI shows
  likely names in yellow and guessed names in yellow italics, with a tooltip saying how sure the name is.
- A legend explains the colour wherever marked names appear: the main window's status bar (file list), the audio
  player (track list), and the script text view.
- Where the status comes from: file names `Rpf9Name.Status` ('l' = likely, i.e. only OpenVI-CE lists it) →
  `File.NameConfidence`; audio streams `AwcStream.NameConfidence` (shipped list column 3); script names the
  confidence of `natives.json` entries (`ScriptDisassemblerVI.UncertainNativeNames`) and the `?` / `??` markers of
  `script_names.txt` (`ScriptTypesVI.UncertainIdentifiers` / `UncertainStrings` for hashed literals).
- Shared code: `RageLib.Common.NameConfidence`, `SparkIV.WinUI.Services.NameMarks`, brush `UncertainNameBrush`
  (App.xaml, per theme).

## Hash rule

- Member hash = low 64 bits of Murmur3 x64-128 (seed 0) of the lowercase path relative to its archive.
- `/` is the separator, and folders are part of the path.
- Extensions are dropped before hashing. The exception is `.xml`, which is kept: 110 kept, 0 dropped. Every other
  extension in file_list (zmap, zbdr, zas, zmt, …) is always dropped.
- More exactly: the dropped extensions are the resource types (the table in `Rpf9Extensions`), whose type code the
  TOC stores. A plain file has no type code, and its whole name with all extensions is hashed:
  `config/chunklist.txt`, `config/sounds_common.dat166.rel`, `config/audioconfig.dat26.rel.nametable`. So for an
  unnamed plain file the extension is unknown too, and SparkIV shows none (it used to show a made-up `.bin`).
- The extension SparkIV shows comes from the member's type code (entry byte 5 for plain members, 255 = no type;
  resource byte 16 for resources), not from the hash or a name list's guess.
- **Two members can share a path hash** because the extension is not hashed: `levels/americas/navmeshes/navmeshes_swaps`
  is a nested archive (code 0) in the Xbox `navmeshes.rpf` and a metadata file (code 11, `.pmt`) in the PS5's;
  the Xbox `navmeshes.rpf` even has both (`navmeshes_swaps.rpf` and `navmeshes_swaps.zmt`).
- **PS5:** the same paths, so the same hashes and names. But a plain member whose full name has a typed extension
  writes the PS5 letter, which changes its hash: `ttdb/globalduplicates.ztdup` (Xbox) = `ttdb/globalduplicates.ptdup`
  (PS5, `F21B0A3A596126D5`). The PS5's shader databases are `shaders/v2/fxdb/sga_ps5_final.fxdb` and
  `sga_ps5_final_init.fxdb` (eboot builds "sga_ps5_" + config; the Xbox's `sga_xbsx_final.fxdb`).

## Methods (tools in the scratchpad, not in the repo)

1. **Directory × leaf corpus (`fnres`).** Every directory that has named members (684 in total) is combined with every
   leaf from a corpus, plus the kept extension. Each candidate is tested against all unnamed hashes.
   The corpora were strings harvested from all archives (rpf9extract `HARVEST=`) and anim clip dictionaries
   (plaintext dict/clip names). Further sources: zlib `.mrf` "MoVE" networks, level data and pack lists.
   - Throughput: about 1.5e9 candidates in about 25 s on the CPU.
2. **Numeric names (`fnres NUMERIC=`).** Decimal, hex and 8-digit hex numbers up to 2^32 in every directory. This named
   every unnamed member of the occlusion archive (2,570) and 49 hex names.
3. **Grid and number patterns (`fnpatterns.py`).** Vary one token of a known name: numbers keep their width, grid cells
   run a0..z40, plus number+letter cells. This named 4,020 minimap `.zbdr` cells.
4. **Anim scenes (`fnzas.py`).** The pattern is dictionary `a@b@c` + `@` + scene, where the scene is the last segment
   or `mission_lastsegment`, plus common suffixes. This named 1,560 `.zas` files from the story pack dictionaries.
5. **Streaming token variation (`fnvary`, C#).** Works per container and checks only that container's unnamed hashes.
   - Every known path is split into tokens at `_ / @ . - +` and at letter→digit boundaries.
   - One token at a time is replaced by numbers 0..999 in the same width, letter+number cells, or the container's
     1,500 most frequent tokens. An optional extra vocabulary file can be added.
   - Candidates are hashed on the fly and never stored, so memory stays flat.
   - Finds become seeds for the next round.
   - Hold-out check: with half the known vehicle propset names hidden, it recovers 95 % of them.
   - Results: 260 new names, mostly scenario anim scenes, beyond the database.
   - Do not use the earlier Python approach that built all candidates in memory first. For vehicle propsets it reached
     about 330 M strings and 37 GB of RAM, then stalled.

## GTA6-StringsDatabase (OpenVI-CE)

- Source: https://github.com/OpenVI-CE-Team/GTA6-StringsDatabase (local clone in `reditec\GTA6-StringsDatabase`).
- Contents: about 1.18 M names, partly leaf names and partly relative paths. Each archive has a `.txt` name list and a
  `.hashes` list of 64-bit entries, some with an added 32-bit value.
- The DB names were used as a leaf corpus for `fnres`. Result: 416,474 hits in 23 s. Every name found by methods 1–4
  is also in the database.
- **Credit:** the database is the work of the OpenVI-CE team. SparkIV uses it with written permission from i64_re
  (OpenVI-CE), received 2026-11-28. The database's own licence is "All rights reserved".
- What the repo contains:
  - Not the database itself: the permission covers using its names in SparkIV, not mirroring the database. The
    maintainer keeps a local copy (and the full name tables built from it, `data/names/gtavi/files/`).
  - `licenses/GTA6-StringsDatabase-NOTICE.txt` and `-LICENSE.txt`: OpenVI-CE's notice and licence, unchanged.
  - `src/SparkIV/Data/GTAVI.names.tsv.br`: the list SparkIV ships.
    - Format: `hash<TAB>path within its archive`, Brotli-compressed, 14 MB (50 MB unpacked).
    - Contents: 1,001,729 names. 585,112 come from the file_list name list and 416,617 are resolved names (database
      plus our own).
    - Its header names OpenVI-CE, i64_re and the SparkIV contributors.
    - It is copied to the app's `Data` folder; the notice and licence files from `licenses/` go to the app's
      `licenses` folder.
  - `tools/re/file_names_extra.tsv`: all 416,653 resolved names (database and own).
  - `tools/re/gtavi_script/script_names.txt`: includes the 58,779 hashed script literals from the database, in a
    marked section.

## SparkIV integration

- `GtaVIFileSystem` loads names in this order; later entries win:
  1. the shipped `Data\GTAVI.names.tsv.br` next to the executable
  2. an optional user `file_list.tsv`
  3. an optional `%LOCALAPPDATA%\SparkIV\file_names_extra.tsv`
- `Rpf9NameDictionary.LoadNameList` reads `.br` files through a BrotliStream and skips `#` lines.
- Format: `hash<TAB>relative/path.ext`. `Rpf9NameDictionary.LoadNameList` accepts this two-column form.
- The file's size is part of the name-cache key, so a changed list rebuilds the cache.

## Script literals from the database

joaat of the DB names, plus their leaf, extension-less and `@`-prefix variants, was tested against the 248,376
distinct u32 constants in the story scripts:

| | Distinct constants named | Constant uses named |
|---|---|---|
| Before (own corpora) | 11,060 | 195,608 of 1,569,827 (12.5 %) |
| After (+ database) | 69,838 | 372,578 (23.7 %) |

- 61,707 hits against about 71 expected by chance.
- Most hits are speech and dialogue context names (the `.awc` names in the audio archives), anim dictionaries and
  scenes, and script layout names.

## 2026-11-29: inventory, PS5 names, GPU path search

**Inventory** (scripttest `--unnamed`, every member at any depth): Xbox 1,255,039 members, 22,072 unnamed (1.76 %),
13,869 distinct hashes; PS5 1,559,894 members (it adds bvh8 packs), 26,746 unnamed (1.71 %), 18,083 distinct.

**Tools (in the repo now):**
- `tools/re/names/rpf9hash.py`: the path hash in Python (`--find` mode for candidate lists).
- `tools/re/names/try_candidates.py`: candidate words (+ `_`-prefixes, extensions, common folders) against an
  unnamed list. All strings.tsv texts: 116,138 words, no hit.
- `tools/re/names/ps5_variants.py`: every known path rewritten for the PS5 (z→p in plain names, bvh4→bvh8,
  xbsx→ps5): 4 hits (the two shader databases, `globalduplicates.ptdup`, `data/ui/scaleform/scaleform_platform_ps5`).
- `tools/re/names/digit_mutate.py`: numbered siblings → every number of the same width; 174.7 M candidates
  (CPU hasher, 27 s) gave only 2 (`scriptlayout/overpassidiots_highway110east/west`): the rest are not number variants.
- `tools/re/names/add_found_names.py`: writes hits into the tables (unnamed rows → verified; PS5-only members →
  `files/ps5.tsv`).
- GPU path search (scratchpad `gpumurmur`, ILGPU, RTX 2060): prefix + 1..4 words + suffix, MurmurHash3 on the GPU,
  targets sorted for binary search; 1.7–2.5·10⁹ candidates/s. A 64-bit hit is never chance.

**PS5 bvh8 packs:** `story000_bvh8_concat.rpf` has 60 nested archives that the Xbox lacks; all named:
`levels/americas/map/terrain/<region>/<cell>_bvh.rpf` (51), `<region>/<region>_bvh.rpf` and `_lod_bvh.rpf` (8),
`.../tr_cal/tr_cal_merged_bvh.rpf` (1). Their members: `<cell>_<NNN>_slod_children<N>` (3,264) and
`<cell>_slod<N>_children<N>` (881). Total 4,209 PS5 names, all `verified`.

**Speech voices (biggest open block, 9,128 names):** the 652 unnamed subtitle databases per language (×13) are the
ped voices' lines (gang members, police), and Core.Speech.Ped.rpf has exactly 652 unnamed `.awc` banks. Named ones
show the scheme: `0748_drunk_male_white_all_01` (both the `.awc` bank and the subtitle file `0748_…`; drunk voices are
0748–0803). The audio metadata indexes every voice as joaat(name) (`speech2_common.dat18.rel` and the type-31 objects
of `game_common.dat581.rel`, 869 voice hashes in both), so a candidate can be checked three ways. Tried on the GPU:
number × role (3k and 25k words) × male/female × 13 ethnicities × 11 areas × 01–20: no hit; the other roles must be
multi-word or follow another scheme. The u32 at +8 of a voice object is not joaat of the name.
Lead for the roles: with the speech contexts named (below), the contexts a bank has show its role: dealers
(BRIBE_OFFER, DELIVERY_ACCEPT/REJECT, 46 banks), police/SWAT (MAKE_PERIMETER, UNIT_READY, CALLOUT_FLASHBANG), clerks
(CLERK_WELCOME/THANKS/FAREWELL), dancers, tourists (PHOTO_CHEESE, SELFIE_CHEESE), muggers (JACK_VEHICLE, ROB_START,
THREATEN_MUG), bartenders, staff, gym goers (INTENSE_LIFT). Still no hit with 121 such role words × gender ×
17 ethnicities × 20 areas (incl. vice, keys, grassrivers …) × 01–12, nor with the 113 ped model names in the name
tables (`a_m_y_aa_tourist_casual_mixed_mid_00`, `s_m_m_barstaff_low_00`): the drunk voices' scheme is not shared,
or the role words are compounds. A two-word role run (number × 3,000 name tokens² × male/female × 6 ethnicities ×
all/urban/rural × 01–12, 7.3·10¹² candidates, 63 min on the GPU) found nothing either.

**Audio track names, 2026-11-29 (`data/names/gtavi/audio.tsv`):**
- **Ped speech** (Core.Speech.Ped.rpf: 704 voice banks, 388,154 tracks, 10,122 distinct ids, before: none named).
  The voices use RDR2's context names (RDR2 numbered voice banks `1048_A_F_M_…_01.txt` in RAGE-StringsDatabase):
  176 RDR2 track names hit against 0.3 expected. Accepted only as numbered families (`STEM_01` and `STEM_02` both
  ids): 65 families from RDR2 stems (`OPENS_FIRE`, `BUMP`, `PLEAD`, `CHALLENGE_THREATEN` …, status likely), 138 + 86
  from a GPU search over two-word stems (`GENERIC_GREET`, `OFFICER_DOWN`, `STAFF_WELCOME`, `GREET_JASON`,
  `GREET_LUCIA` …, guess). 794 ids, 67,115 of 388,154 tracks named. Tool: `tools/re/names/add_speech_names.py`.
- **GPU family search** (scratch `gpufam`): stem = 1..4 words; the kernel reports a stem only when both
  joaat(stem_01) and joaat(stem_02) are ids (29 bit). Important: joaat is a 32-bit state machine, so with more than
  ~10⁸ stems most real families also get **alias stems** (random words reaching the same inner state:
  `ONOURTAIL_LOSE_LIVER` explains 32 ids). Only small search spaces (two words, ≤ 8k vocabulary) give real names;
  larger ones need a second check.
- **Bank-word check** for sound effects: a family is accepted when one of its stem words occurs in the name of a bank
  it is in (`BEAR_SCREAM` in `bear_b.awc`, `HORN_BOAT` in `vehicles.horns`, `DODO_AILERON` in `dodo.awc`). 395 ids
  (`DRIP_WATER_01`–`25`, `CERAMIC_DISH_01`–`24`, `PARACHUTE_DEPLOY` …), status likely.
- **RDR2 track tokens as vocabulary** (later on 2026-11-29): 6,742 words split from all RDR2 track names, two-word
  stems (4.6·10⁷) against the 66,231 sound-effect ids: 616 families (0.7 expected by chance), so 616 real family
  states, but the texts are aliases (`IDIOT_AWAO` in `monkeys_other_b.awc`, `SUSAN_THOROUGHBRED` in a vehicle bank):
  615 fail the bank-word and the RDR2-stem check, 1 passes (`SERVICE_SPC`, `gun_shot_sniper_service.awc`, not taken).
  Three words from the top 2,000 (8·10⁹ stems) give 104,839 "families", all aliasing. The real stems of these families
  are not in RDR2's vocabulary. Scratch: `famcheck.py`, `gpufam\o_rdr2.txt`.

**Dead ends checked:** dispatch stream ids (1.06 M) are not in the scanner metadata (police_scanner*.zmt,
scannerreport*.zmt: hit counts below chance) and are not joaat of its text fragments (117 hits vs 120 expected);
script program ids are not joaat(script name); RDR2 and GTA VI share no native hash.

## Still unnamed (13,899)

| Area | Count | Note |
|---|---|---|
| `characters_secondary_motion.rpf` (zsm) | 947 | combinatorial character/part names |
| `scriptdata_story000_final.rpf` | 857 | no named siblings |
| `cine.rpf` anim scenes (anim + story000) | 865 | cutscene names |
| `waypointrec.rpf` (story000 + data) | 1,167 | recording names |
| `german_final.rpf` | 652 | language data |
| audio sub-archives | ≈1,500 | |
| `am_boats.rpf` | 572 | |
| `minimap_maps_bvh.rpf` | 438 | |
| `vehicle_propsets.rpf` | 216 | mostly one-off branding words; token variation finds none |

By type: zmt 3,710 · bin 2,426 · zas 2,103 · zmap 1,780 · zsm 1,097 · zldbmt 666 · zvert 611.
