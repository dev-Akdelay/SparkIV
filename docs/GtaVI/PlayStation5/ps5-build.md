# GTA VI PlayStation 5 build

Status: **archives read** (index, names, member data incl. encrypted members) with the same code as the Xbox build,
reading everything from the user's own `eboot.bin`; **textures** (pools and dictionaries) and **audio banks** open.
Static analysis of `eboot.bin` in Ghidra started.
Author: SparkIV research (2026-11-29). Sources: the PS5 dump itself (`eboot.bin`, the `.rpf` / `.ttpf` files),
compared with the Xbox Series build.

## eboot.bin

- A **decrypted SELF**: magic `4F 15 3D 1D`, at 0x18 the u16 segment count (12), at 0x20 the segment table (32 bytes
  each: u64 flags, u64 file offset, u64 stored size, u64 size), then the plain ELF header (here at 0x1A0, x86-64,
  e_type 0xFE10). A segment with flag 0x800 holds the data of program header `(flags >> 20) & 0xFFF`; all are stored
  plain (stored size = size). The code segment (143 MB) has the entropy of x86-64 code (6.6 bits/byte).
- Program headers: code at vaddr 0 (0x8F692DC bytes), rodata at 0x8F6C000, data at 0x9ECC000 and 0xA3F0000, dynamic
  linking data at 0xE7C54F0 (with `PT_DYNAMIC`), TLS, GNU_EH_FRAME / GNU_RELRO.
- **Position independent**: pointers in data are 0 in the file and set at load time by `R_X86_64_RELATIVE` relocations
  (`DT_RELA` = 0xE7D14C8, 621,613 relative relocations; target = addend).
- `tools/re/ps5/self2elf.py` writes a plain ELF (e_type changed to ET_DYN) that Ghidra's ELF loader takes;
  `tools/re/ps5/ps5_elf.py` maps addresses and reads relocations; `RageLib.GtaVI.Pc.Ps5Eboot` does the same in SparkIV.

## RPF9 archives

Same format as the Xbox build (magic `9FPR`, same header layout; one header byte differs, `0F 07` vs `0F 09`).

- **TOC cipher**: the same table cipher. The tables are byte-identical to the Xbox ones (same SHA-256), at file offset
  0x9B81130. The 8 TOC contexts are different keys in the same layout: both builds have a run of 22 contexts
  (stride 0x1100), the TOC ones are places 2..9 (PS5 0x9EB6C44, Xbox 0x66E6B64); the first and the last four are
  identical in both builds. Found by scanning for runs of 16 S-boxes (256-byte permutations), `find_contexts.py`.
- **Header IV**: derived from the known first plaintext block of every TOC (u32 1, 0, 5, 0x18):
  IV = D_ctx6(ct0) XOR pt0 = `7d27cb09…` for all archives tried, and found in the eboot at 0x9B0DE30
  (`ps5_secrets.py`).
- **Member payload keys**: the descriptor array (21 records: u32 0x02000000, u32 id, u64 pointer, u64 0x10F4) is at file
  0x9F211B0; its pointers are 0 in the file, the relocations point them at the key blobs of the 22-context run (same
  places as in the Xbox build). The 8 payload keys (kind 0x2718CE5D) have ids 0x10000021..28 (Xbox 0x10000029..30).
  The payload tables lie 0xA000 / 0xB000 after the TOC tables, as in the Xbox build.
- **Compression**: members are **raw deflate** (no zlib header) where the Xbox build has zlib; pages of a large member
  start on 16-byte boundaries as with zlib (`Rpf9Resource.UnpackRawDeflate`).
- Result: every member of common.rpf (418), data.rpf (659), levels.rpf and packs.rpf decodes to its full size.

### Type codes and extensions

The PS5 eboot has the same extension table as the Xbox exe with the platform letter **p** in place of **z**
(`.ptd`, `.pdr`, `.pmt`, `.pscript` …; pointer arrays at vaddr 0x9ED4220 for codes 0..18 and 0x9ED9740 for 64..115,
each with three rows: p, i, #). One exception: code 92 is written `iasf` in the p row. Plain members carry the code
too (entry byte 5); 255 means "no type" (the extension is part of the name: `.awc`, `.xml`, `.meta` …).

The 64-bit path hash leaves out the extension. Two members can therefore share a hash and a path: on the Xbox,
`levels/americas/navmeshes/navmeshes_swaps` is a nested archive (code 0, `.rpf`, 1.3 GB); on the PS5 the same path in
`navmeshes.rpf` is a metadata file (code 11, `.pmt`, 247 KB, PSIN with the navmesh swap names such as
`grayson_fire_burnt`, `ky_34_yard_sale`) and the archive lives in `navmeshes_concat.rpf`. SparkIV now takes the
extension from the type code whenever it is not 255 (on both platforms); a name list's extension is only a guess.

The name tables need no PS5 version: the hashes are over the same paths (`sfx/core.score` → `0C8D0783AEC05AE8` in
both builds), so the shipped names apply; only the extensions of typed members differ (and come from the code).

## Textures

- **Texture pools (`.ttpf`)**: no RDS5 container. The ETPF catalog (version 624, Xbox 634) is at the start of the
  file and the textures follow uncompressed, at their catalog offsets in the file. The 16-byte records have the
  Xbox layout. A texture may be followed by unused space up to the next one.
- **Tiling**: 4 KB tiles as on the Xbox. 64 KB tiles (modes 0/1: large single-mip textures, UI, arrays) use another
  swizzle: the 4 KB pattern, continued to bit 15 with alternating y and x bits (`TtpfPool.Ps5Patterns`). Measured
  for 8- and 16-byte elements by matching unique blocks of a PS5 texture against the Xbox pixels of the same asset;
  the 1/2/4-byte rows follow the rule.
- Checked: ttdb_graphics 912/912 readable, 891 byte-identical to the Xbox decode (the other 5 have an Xbox mip level
  in an unsupported BCPack codec), ttdb_ui 397/397 identical, ttdb_vehicles 776/776 readable, 277 identical (8 others:
  Xbox BCPack mips).
- **Texture dictionaries (`.ptd`)**: same layout, but the texture object is 16 bytes longer (its inner pointer is to
  t + 0x60 instead of t + 0x50). textures_concat.rpf: 33 of 40 sampled open; the other 7 are empty dictionaries.

## Scripts

The story scripts (`pack\story000\story000_script_concat.rpf` → `script_story000_master.rpf`, 745 `.pscript`) are
the Xbox scripts with the same sizes and the **same bytecode encoding** (opcode multiplier, operand multiplier, K and
K2 are identical). The only difference is the NATIVE operand: the handler's address in the executable, here a
virtual address in the eboot (Xbox: an RVA in the exe). In cashiercooperates: 28,964 of 30,761 instructions are
byte-identical, the other 1,797 are NATIVE calls.

`ScriptCodecVI` reads the constants from the eboot with clang variants of its code signatures:

| | Xbox (MSVC) | PS5 (clang) |
|---|---|---|
| dispatch | `imul eax,eax,M` ; `movzx ebx,ax` ; `jmp [r12+rbx*8]` | `imul eax,eax,M` ; `movzx r13d,ax` ; `jmp [rsi+r13*8]` |
| operand decode | `vpxor xmm0,[rip+K]` ; `vpmovzxbw` ; `vpmullw xmm0,xmm6` | the same |
| operand multiplier | `vpbroadcastw xmm6,[rip+Mb]` | `vpbroadcastw xmm1,[rip+Mb]`, kept on the stack |
| second key | `vmovq xmm0,[rsi+8]` ; `vpxor xmm0,[rip+K2]` | `vmovq xmm0,[r11+8]` ; `vpxor xmm0,[rip+K2]` |
| native hash | `cmp dword [rcx+10h],0` ; `js` → `movabs` | `cmp dword [rdi+10h],0` ; `js` → `movabs` |

The native's hash is read from its handler as on the Xbox (the handler stores it when called with a negative
argument count). Checked against the 745 Xbox scripts: 6,740 distinct PS5 native addresses, every one maps to the
same hash as its Xbox counterpart; all 745 scripts decompile to **identical text** on both platforms. The native
names (keyed by hash) work for both.

A third-party PS5 native database (gta6-native-db, `natives.tsv`: hash, name, `ps5_handler` for 6,649 natives)
agrees: its handler address equals the script operand for all 6,618 natives it lists; its 80 real names are the
ones SparkIV already ships. SparkIV does not need or ship it.

Finding on the way (Xbox too): handlers that save xmm registers first have their argument-count test 0x40 bytes in;
the search window was 0x30, so two natives (`_0x18C6D4AAB7600333` and one more, 390 calls in the story scripts)
showed as `native@044C5450` / `native@044C7070`. The window is now 0x60.

## Shaders

`shaders.rpf` holds `shaders/v2/fxdb/sga_ps5_final.fxdb` (244 MB) and `sga_ps5_final_init.fxdb` (the eboot builds the
name as "sga_ps5_" + config; Xbox: `sga_xbsx_final.fxdb`). Both are SGD5 shader databases with the Xbox layout
(shared parameter blocks, string table, six stage lists, effects), but each shader record is stored **uncompressed**
and is an AGC program: magic `sgaProg\0`, then a header with offsets, the RDNA machine code (`s_*`/`v_*`
instructions, padded with `s_code_end` 0xBF9F0000) and further sections (`sl00`, `barefoot` …). The Xbox records are
`0x000DDCE7` + raw deflate of a DXBC/DXIL container. `Sgd5Database` reads both: 17,331 shaders / 912 effects
(final) and 941 / 22 (init); SparkIV exports PS5 shaders as `.sgaprog`.

## Audio

`audio_concat.rpf` holds the same 103 sound archives as the Xbox `audio.rpf` (`sfx/Core.Score.rpf` …), and the
`.awc` banks in them are byte-identical to the Xbox ones (radio tracks, door sounds), so the AWC player and the track
names work unchanged.

## Why `X.rpf` and `X_concat.rpf`

The PS5 splits each Xbox archive in two, by member type:

- **`X_concat.rpf` holds every nested archive** (`.rpf` members) of the Xbox's `X.rpf`, nothing else.
- **`X.rpf` keeps the loose files** (metadata `.pmt`, `.pdatb` …), which is why some of them are tiny.

Together they are the Xbox archive (member counts):

| archive | PS5 `X.rpf` | PS5 `X_concat.rpf` | sum | Xbox `X.rpf` |
|---|---|---|---|---|
| levels | 29 (28 .pmt, 1 .rpf) | 2,049 .rpf | 2,078 | 2,078 (2,050 .rpf, 28 .zmt) |
| anim | 30 .pmt | 235 .rpf | 265 | 265 (235 .rpf, 30 .zmt) |
| textures | 2 | 20 .rpf | 22 | 22 (20 .rpf) |
| navmeshes | 1 .pmt | 28 .rpf | 29 | 29 (28 .rpf, 1 .zmt) |
| data | 660 (658 .pmt, 1 .rpf, 1 .pdatb) | 40 .rpf | 700 | 699 (41 .rpf, 657 .zmt) |
| packs | 112 .pmt | 59 .rpf | 171 | 172 (59 .rpf, 113 .zmt) |
| script | (none) | 2 .rpf (`script_concat.rpf`) | 2 | 2 .rpf |

(One nested archive per top-level archive, e.g. a 0.7 MB one in `data.rpf`, stays in the small part.)

**Compression rule of the PS5 build:** a member is compressed (raw deflate) **only when it is encrypted**. In
data.rpf 275 of 658 metadata files are compressed, exactly the 275 encrypted ones (levels 1/1, packs 10/10, anim 16/16,
textures 1/1); inside nested archives the 745 encrypted scripts are compressed and the 2,309 unencrypted
`scriptdata` files are not (on the Xbox all 2,309 are compressed). The PS5 package (PFS) compresses everything
itself and the console decompresses it in hardware on read (Kraken); encrypted data would not compress there, so the
game compresses those members before encrypting them and stores everything else raw.

So the most likely reasons for the split: nested archives are opened **in place** (their table of contents and
members are read straight from the parent file), which needs their bytes stored contiguously and uncompressed; the
`_concat` files are those archives concatenated, while the small archives with the metadata the game scans at
start stay separate (small to read, possibly an earlier install chunk; the dump's `sce_sys` has no PlayGo data to
confirm the latter). Both executables contain the string `concat` (used to build the name); the Xbox build has no
`_concat` files.

## Archive set and size

The PS5 install is 540.7 GB against the Xbox's 208.6 GB. The PS5 splits the big archives into a small one and a
`*_concat.rpf` (`levels_concat` 188.6 GB, `audio_concat` 27.3 GB, `navmeshes_concat` 24.8 GB, `anim_concat` 14.6 GB,
`packs_concat` 11.4 GB, `data_concat` 1.5 GB, `textures_concat`, `script_concat`); the texture pools are 163.1 GB
against 57.9 GB.

The `_concat` archives store their members **uncompressed** (stored = decoded size), the Xbox ones compressed:

| Sample (4 nested archives each) | Xbox stored / decoded | PS5 `_concat` |
|---|---|---|
| navmeshes | 0.33 (10,350 members, 2,938 MB decoded) | 1.00 (10,349 members, 2,938 MB) |
| levels | 0.29 | 1.00 |
| packs | 0.70 | 1.00 |

Audio (Opus) and movies (Bink) are about the same size in both builds. The content is the same; the PS5 most likely
compresses at the package / file-system level (hardware Kraken), so a dump holds the data uncompressed.

### Same quality (checked 2026-11-29)

The PS5 build has **no higher-quality assets**; its size comes from storing them uncompressed, plus its extra BVH8
ray-tracing data.

- **Texture pools**: all 357,110 textures of the 46 pools both builds have (matched by asset key, scratch harness
  `--poolcmp`) have the same width, height, mip count and format; none is larger, smaller or different on the PS5. The
  detiled DDS data are 137.9 GB (Xbox) against 139.2 GB (PS5, +1 %: tile padding); the pool files 57.9 GB against
  163.1 GB (the Xbox pools compressed, the PS5 pools raw). `ttdb_vehicles_loose_1_1.ttpf`: 849 MB / 6,560 MB with
  6,144 / 6,165 MB of texture data.
- **Nested archives** (`--nestcmp`, members matched by path): every member type has the same decoded size or within a
  fraction of a percent; only the storage differs. `navmeshes`: `.znv` 5,148 MB stored on the Xbox, 14,707 MB on the
  PS5, both 14,706 MB decoded. `anim`: `.zcd` 3,578 / 6,530 MB stored, 6,529 MB decoded. `levels` (2,050 nested
  archives): `.zdr` 43,269 / 93,158 MB stored, 93,083 / 93,155 MB decoded; `.zmt` 4,094 / 26,964 MB stored, 26,965 MB
  decoded both. Drawables differ by a few bytes (the PS5 packs the meshlets' vertex lists differently, the vertex data
  are identical, see [drawable.md](../XboxSeries/formats/drawable.md)).
- **BVH**: the one thing that differs. The Xbox has `core_bvh4` (7.7 GB); the PS5 has `core_bvh4_concat` (32.1 GB,
  its `.zbdr` decoded 127 GB against the Xbox's 117 GB: platform-specific acceleration structures) **and** a second set,
  `core_bvh8_concat` (33.2 GB) plus `story000_bvh8` / `shared_minigame000_bvh8`, which the Xbox doesn't have. BVH8
  (eight children per node) suits the PS5 Pro's ray-tracing hardware; that it is meant for the Pro is a guess.

So of the 332 GB more, about 270 GB are compression (levels 118 GB, texture pools 105 GB, navmeshes 18.5 GB,
story000 12 GB, anim 10.5 GB, packs 7 GB) and about 59 GB the BVH4/BVH8 data (7.7 GB on the Xbox, 66.5 GB on the PS5).

## SparkIV

- `Rpf9Secrets` has a build profile per platform (fingerprints only: offsets, prefilter sums, SHA-256); the profile is
  chosen by the executable's name (`eboot.bin` = PlayStation 5), the other one is tried after it.
- `GtaVIFileSystem.GameExecutable` finds `game_scarlett_master.exe` or `eboot.bin`. When the folder is chosen,
  `Rpf9Secrets.HasCipherData` checks the fingerprints at their usual offsets (milliseconds) and SparkIV turns down
  another game's `eboot.bin` with a message.
- Extensions per platform: `Rpf9Extensions.Name(code, platform)`, `GtaVIFileSystem.PlatformLetter`; viewers and file
  types know `.ptd`, `.pldbmt` and the other p names (`Rpf9Extensions.Canonical` maps them to the Xbox spelling).
- A member whose type neither its code nor its content tells gets no extension (it used to get a made-up `.bin`).
- Models (`.pdr`, `.pdd`, `.pft`) open in the model viewer like the Xbox ones, textured from the PS5's own pools
  (`F:\PS\data\ttdb`, found from `eboot.bin`'s folder); format: [drawable.md](../XboxSeries/formats/drawable.md).
  Checked on 10,000 PS5 files and in the viewer (`int_toi_1_gfa_abd_detail_geo.pdr`: same picture as the Xbox file).
- Games: GTA VI has the platforms Xbox Series and PlayStation 5.
- Scripts decode with the PS5 eboot (see Scripts above); native names come by hash, as on the Xbox.

## Ghidra

Project `C:\Users\redit\Tools\ghidra_projects\gtavi_ps5_full` (Ghidra 12.1.4, JDK 21), imported from the unwrapped ELF
(`gtavi_ps5_eboot.elf`, x86:LE:64, gcc calling convention), full auto-analysis started headless with
`run_gtavi_ps5_analysis.bat`; log `gtavi_ps5_full.log`. The analysis finished on 2026-11-29 at 04:08 after 11,876 s
(longest analyzers: non-returning functions 3,546 s, stack 1,263 s, x86 constant references 1,187 s) and was saved.
