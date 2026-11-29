# Audio metadata `.rel` (GTA VI, Xbox Series build)

Status: **container, index and object headers verified** on all 14 chunks of the game; sound objects partly
decoded (see per type); the other kinds only by their header. Read-only.
Author: SparkIV research (2026-11-28/29). Code: `src/RageLib/GtaVI/Audio/RelFile.cs` (container, common headers,
references, groups), `RelSounds.cs` (sound objects), viewer `src/SparkIV/Viewers/RelViewer.cs`.
Sources: the game's own files only (`audio.rpf\core.metadata.rpf`), the RAGE audio metadata of GTA V as orientation
(same family: `sounds.dat54.rel`, `game.dat151.rel` ...). Statements marked *likely* rest on value statistics, not
on a name or a second source.

All numbers are little-endian. "joaat" is Jenkins one-at-a-time over the lower-case text.

## Files

`audio.rpf\core.metadata.rpf\config\`, named `<chunk>.dat<version>.rel` (the version is the first u32 of the file):

| File | Kind (config/chunklist.txt) | Objects |
|---|---|---|
| `sounds_common.dat166.rel` (15.5 MB) | Sounds | 241,999 |
| `sounds.dat166.rel` | Sounds | 0 |
| `game_common.dat581.rel` (19.9 MB) | GameObjects | 115,183 |
| `music_common.dat86.rel` (11 MB) | Music | 86,715 |
| `speech2_common.dat18.rel` | Speech | 25,214 |
| `speechsfx_common.dat18.rel` | Speech | 33,217 |
| `speechanimal_common.dat18.rel`, `speechscanner_common.dat18.rel` | Speech | 2 each |
| `curves_common.dat25.rel` | Curves | 6,471 |
| `dynamix_common.dat61.rel` | DynamicMixer | 4,920 |
| `audioconfig_common.dat26.rel` | AudioConfig | 4,543 |
| `optamp_common.dat20.rel` | ModularSynth | 3,016 |
| `audioconfig.dat26.rel` | AudioConfig | 238 |
| `categories_common.dat41.rel` | Categories | 168 |

Next to them: `config/chunklist.txt` (`group:chunk:kind` per line), `config/packlist_rel.txt` (the 102 sfx archives),
and two name tables `audioconfig(_common).dat26.rel.nametable`.

Plain (non-resource) files keep their whole name in the RPF9 path hash (`config/sounds_common.dat166.rel`); only
resource-type extensions are dropped.

## Container

```
u32  version              = the number in the file name
u32  dataLength
u8   data[dataLength]     the objects; each starts with a type byte
--- tables ---
u32  lengthA              bytes after this field
       u32 groups; groups x (u32 first, u32 count); sum(count) x u32 hash
                          (sounds: 592 groups / 758 hashes; game objects: 2,040 / 7,305; others: empty, lengthA = 4)
u32  lengthB; u8 b[lengthB]   (speech and sounds use it; layout unknown)
u32  count; count x (u32 nameHash, u32 offset)    the object index
...  further tables (offset lists), unknown
```

- **Index**: one entry per object. `nameHash` = joaat(lower-case object name); verified against the name tables
  (238 of 238 and 4,543 of 4,543). `offset` is relative to the start of `data`. Offsets are unique.
- An object reaches up to the next object's offset (or the end of `data`).
- **Object number** = the object's place in data (offset) order. Sound objects refer to children by it.

## Name tables (`.nametable`)

Object names, each ending with a zero byte. The u24 *name offset* of an audio-config object is the byte offset of
its name in this file (all 238 / 4,543 objects). SparkIV shows the file as text, one name per line.

## Object headers

| Kind | Header |
|---|---|
| Sounds (most types) | the sound header below |
| Sounds types 49, 53, 54, 57, 64, 68, 69 | u8 type, u32 flags |
| GameObjects, AudioConfig | u8 type, u24 name offset, u32 flags |
| Music, Curves, Categories, DynamicMixer, ModularSynth | u8 type, u32 flags |
| any kind, type 255 (group) | u8 type (+ u24 name offset in GameObjects / AudioConfig), no flags |
| Speech | none (see below) |

*Flags* are two bits per flag; `0xAAAAAAAA` means all unset (as in GTA V's tri-state flags).

### Sound header

```
u8  type
u8  groupMask                     bit g set -> a flag byte for group g follows (groups 0..7 in order)
u8  flagByte[popcount(groupMask)]
    fields: for each flag byte (group order), for each set bit (bit order): one field of fixed size
```

Field sizes by `group.bit` (bytes). Solved from the type 12 objects whose stream id directly follows the header
(19,850 of 20,305 agree; the rest are chance hits) and from types with one dominant payload length (≥ 90 % agree):

| group | bit 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7 |
|---|---|---|---|---|---|---|---|---|
| 0 | 3 | 3 | 7 | ? | – | – | – | – |
| 1 | 8 | 4 | 2 | 2 | 2 | 2 | 2 | – |
| 2 | 2 | 2 | 2 | 2 | 4 | 4 | 2 | 2 |
| 3 | 2 | 2 | 4 | 2 | ? | 2 | ? | 1 |
| 4 | ? | 2 | 1 | ? | ? | ? | 1 | 1 |
| 5 | ? | 4 | 4 | 4 | 4 | – | 4 | 4 |
| 6 | 4 | 4 | 4 | 4 | – | 4 | – | – |
| 7 | – | ? | – | – | ? | ? | 4 | – |

`?` = used but not solved, `–` = not seen. 98 % of the sound objects use only solved fields.

Meaning (value statistics over all objects):

| Field | Meaning | Evidence |
|---|---|---|
| 1.0 (8 bytes) | flags (tri-state, mostly `aa`) | pattern |
| 1.2 (s16) | volume, 0.01 dB — *likely* | most common field; −600…+300 in steps of 100 |
| 2.0 (s16) | pan, degrees | values 0, 45, 90, 270, 315 |
| 2.1 (s16) | pan variance, degrees — *likely* | 360, 180 |
| 3.2 (u32) | category (key of an object in `categories_common`) | 22,186 of 27,028 values are category keys |
| 3.3 (s16) | filter cutoff, Hz? — *guess* | 10000, 5000, 12000 |

## Sound objects (payload after the header)

| Type | Objects | Payload | Status |
|---|---|---|---|
| 6 | 89,092 | u32 objectNumber, u32 objectNumber (or 0xFFFFFFFF), u32 objectNumber | 96 % have exactly 12 bytes |
| 12 | 41,278 | u32 container, u32 wave, u16, u8 n, n × u32 objectNumber | sizes always fit |
| 13 | 233 | u8, u32 container, u32 wave, ... | container/wave verified by stream ids |
| 14 | 15,542 | u8 n, n × u32 objectNumber (children) | when the size fits exactly |
| 16 | 9,093 | u16, u32 container, u32 wave, ... | 7,375 containers are known banks |
| 7 | 877 | u16, u8 n, n × u32 objectNumber | sizes fit; some lists repeat each child |
| 24 | 2,908 | u32 hash, u8, u8 n, n × u32 objectNumber | sizes fit |
| 49 | 5,590 | (flags header) u16 n, n × (u32 entryName, u32 objectNumber, u32 value) — a sound set | size = 7 + 12n always |
| 54 | 2,557 | (flags header) u32 own name hash, ... | all 2,557 |
| 69 | 1,165 | (flags header) u32 container, u32 wave, ... | all hold a stream id |

- **container** = joaat(`<sfx pack>/<bank>`), e.g. joaat("core.animals/dog.rottweiler"). 3,047 known bank names match
  one of the 4,253 containers; none of the 573 checked against the bank of the stream ids disagrees.
- **wave** = joaat(track name), all 32 bits (the bank itself keeps only the low 29 bits as stream id). 755 known
  track names match all 32 bits; 13 did not and were wrong.
- Many types end with `u8 n, n × u32 objectNumber`; for some it is ambiguous (n is often 0), so only the types above
  are decoded.
- Sound-set entry names are joaat of plain words (`run`, `walk`, `sprint`, `soft`, `holster`, `knock_hard` ...;
  447 of 3,157 named).

## Groups (type 255)

In game objects, music and dynamix:

```
u8  type = 255  (+ u24 name offset in GameObjects / AudioConfig)
u32 n
n x (u32 key, u32 offset)     keys ascending; key = name hash of an object of the same file, offset = its data offset
u8  tail[8]                   usually 00000000 01000000
```

Every entry points exactly at its object (114,895 + 84,110 + 4,887 entries). The 274 groups of the game objects hold
practically all 115,183 objects — likely the folders/collections of the authoring tool.

## References between objects

- Game objects refer to other game objects by name hash, mostly in the first field after the header (byte 8 of
  types 42, 18, 17, 250, 230, 251: in almost every object), and to categories.
- The viewer lists a reference only from a field (type + byte position) where at least three different keys occur;
  keys below 2^20 are ignored (speech chunks have keys such as 0x100).
- Game objects hardly refer to sounds by name hash (709 hits, 182 by chance).

## Curves

```
u8  type
u32 flags
u8  pad[3]              (the floats start 4-byte aligned in the object)
f32 minInput, maxInput
    type data
```

The types match GTA V's curve numbering and layouts:

| Type | Objects | Data | Name |
|---|---|---|---|
| 1 | 71 | f32 value | constant |
| 2 / 3 | 204 / 2 | 4 × f32 | linear / linear dB |
| 4 | 926 | u32 n, n × (f32 x, f32 y) | piecewise linear |
| 5 | 8 | u32 | equal power? |
| 6 | 39 | u32 n, n × f32 | value table |
| 7, 8 | 19, 7 | u32 values | exponential?, decaying exponential? |
| 10 | 82 | 5 × f32 | sine? |
| 16 | 102 | not floats (unknown) | ? |
| 17 | 5,009 | u32 n, n × (f32 x, f32 y), u32 n−1, (n−1) × (f32, f32) per segment | piecewise with segment values (new; 5,008 of 5,009 fit 16 + 16n bytes) |

`?` = name taken from GTA V by number only.

## Speech (version 18)

No type byte / flags. Index keys include voices (joaat of `jason`, `lucia`, `tommy`, `arlo_williams`,
`vofx_nonverbal_male`). Voice object:

```
u32 n
n x (u32 contextHash, u16 id, u16 variations)
u32 0
```

speech2: 889 voices, 8,039 contexts, 427,933 variations (`jason`: 64 contexts, id 1012 throughout; `lucia`: 26,
id 1013). The context hashes are not joaat of plain words (a word-pair search stayed at chance level).

## Use for names

- `tools/re/names/confirm_banks_from_sounds.py`: bank names matching a container → `verified` (2,970 raised).
- `tools/re/names/check_wave32.py`: track names against the 32-bit wave hashes (`wave32` / `mismatch`).
- `tools/re/names/add_verified_banks.py`: unnamed banks found by GPU search, checked against container (32 bit) and
  path hash (64 bit); 17 prop banks (`p0050_cardboard_box_medium_empty.awc` ...).
- `tools/re/names/add_soundset_names.py`, `add_rel_key_names.py`: object and set-entry names into strings.tsv.
