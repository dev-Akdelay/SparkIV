# Red Dead Redemption 2 (PC): Which game data SparkIV supports

This file applies only to **Red Dead Redemption 2, PC version** (GTA IV: `docs/GtaIV/Pc/data-support.md`).
Status words as there: **used**, **ignored**, **unclear**, **game logic only**; plus **not yet** for data SparkIV does
not read at all yet.

## Archives

| Data | Status | Notes / source |
|---|---|---|
| RPF8 header, table of contents | used | [formats/rpf8.md](formats/rpf8.md); verified on the game's archives |
| Entry name hashes | used | resolved with the strings database (86.8 % of known hashes named) |
| Stored and deflate entries | used | verified (stored); deflate not seen in the game's archives so far |
| Oodle entries (compressor 2) | used | the game's oo2core DLL; verified (2,195 scripts and the audio banks decompress) |
| Resource entries (RSC8 header rebuilt) | used | header rebuilt from `c`; verified on all `.ysc` |
| Per-entry signature (`a` bit 57), names length | ignored | not needed for reading |
| Folder entries (`0xFE`) | unclear | in the format, not seen in the game's archives |
| Writing archives | not yet | RDR2 archives are read-only in SparkIV |

## File formats inside the archives

| Format | Status | Notes |
|---|---|---|
| `.meta`, `.xml` | used | text, XML viewer (once Oodle is verified) |
| `.rpf` (nested) | used | opened in place |
| `.awc` audio banks | used | shared audio viewer (GTA VI's AWC parser). Codec 0x08 = **Vorbis**: the format chunk is 32 bytes as in GTA VI (codec at byte 28) followed by the three Vorbis header packets (identification, comment, setup), each after a u32 length; the data chunk is 2048-byte blocks of packets, each after a u16 length (0 ends a block). Decoded with NVorbis from the packets directly. Verified: 44 tracks of `ALLIGATOR_NEAR_01.awc` and 1,280 tracks of the five `ANIMALS_HORSES` banks decode, each with exactly the sample count of its header. Multichannel (streamed) Vorbis tracks are not played yet. |
| `.ysc` scripts | not yet (analysed) | header as GTA V x64 (code pages `+0x10`, code length `+0x1C`, natives `+0x2C`/`+0x40`). Native table: byte-chained XOR (seed = low byte of the code length, then each ciphertext byte), then each u64 rotated left by (code length + index) mod 64 – all 120,571 entries of 300 scripts are in the native database. Opcodes are shuffled (table: maybegreat48/GTA-V-Script-Decompiler `ShuffledOpcodes`); all 2,195 scripts walk without error (98 M instructions, 3.9 M native calls). Used to name GTA VI natives (`docs/gtavi-script-bytecode-findings.md`). |
| `.ytd`, `.ydr`, `.yft`, `.ydd`, `.ymap`, `.ytyp`, `.ycd`, `.ymt`, ... | not yet | listed with type and icon; open in the hex view only |
