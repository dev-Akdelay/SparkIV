# Drawables: `.zdr`, `.zdd`, `.zft` (GTA VI, Xbox Series and PlayStation 5)

Author: reditec. Status: **used** (2026-11-29). Reader: `src/RageLib/GtaVI/Models/Rpf9Drawable.cs`; viewer:
`src/SparkIV/Viewers/GtaVIModelScene.cs` (the model viewer of GTA IV, with its OBJ / SMD export).

Worked out from the files alone (no executable analysis). Checked on 18,000 `levels.rpf` files (116,007 geometries,
116 million triangles), 5,865 `packs.rpf` files and 10,000 PS5 files: every file opens, every geometry decodes.

The PS5 build (`.pdr`, `.pdd`, `.pft`) uses the same layout. Its vertex buffers are byte for byte the Xbox ones; its
index buffers pack the meshlets' vertex lists differently (`hand_fo1_000_nude_full`: 3,728 vertex references instead
of 3,577), with the same triangles.

## Resource roots

Pointers are 64-bit, `0x50000000 + offset` into the system section, `0x60000000 + offset` into the graphics section.

| file | extension code | root |
|---|---|---|
| `.zdr` | 2 | the drawable at system offset 0 |
| `.zft` | 3 | fragment; its main drawable at the pointer at +0x18 (the drawable's name ends in `.#ft`) |
| `.zdd` | 4 | dictionary: +0x20 name hashes, +0x28 u16 count, +0x30 array of drawable pointers |

Vehicles are modular: `baller8.zft` is the far version (2,608 triangles); the detailed body is `baller8_hi.zft`
(179,228 triangles in 38 meshes), each body part (bonnet, bumpers, spoiler …) its own fragment with `_hi` / `_mid`
versions.

## Drawable

| offset | content |
|---|---|
| +0x10 | shader group |
| +0x20 | bounding sphere: centre x, y, z, radius |
| +0x30, +0x40 | bounding box min, max (vec4) |
| +0x50 … +0x68 | four level-of-detail lists (high, medium, low, very low), each → { pointer to model pointers, u16 count, u16 capacity } |
| +0x70 | four LOD distances (floats; 9998 = always) |
| +0x80 | render masks (u16 per LOD, `0xFF01`) |
| +0xA8 | name (`hand_fo1_000_nude_full.#dr`, `vfx_litter_06.#ft`) |

Peds' drawables are offset: the hand/arm mesh's own box is z −0.16 … 0.51, the drawable's 0.84 … 1.51 (one metre up:
the skeleton's root height).

## Model

| offset | content |
|---|---|
| +0x08 | pointer to the geometry pointers |
| +0x10 | u16 count, u16 capacity, u16 bone count (170 for a ped part), u16 |
| +0x18 | bounding boxes (one per geometry: min vec4, max vec4, followed by the geometry's index info) |
| +0x20 | u16 shader index per geometry |
| +0x28 | skinned models: bone tags (sorted u32 hashes, as many as the bone count) |

## Geometry (0xA0 bytes)

| offset | content |
|---|---|
| +0x08 | vertex buffer (inline at +0x50) |
| +0x40 | index info → { pointer to the index buffer, u16 meshlet count, u16 triangle count, u32 vertex reference count } |
| +0x50 | vertex buffer: +0x08 u32 size in 4-byte words, +0x18 graphics pointer, +0x40 pointer to a copy of the stream table |

The index buffer: +0x08 u32 size in 4-byte words, +0x18 graphics pointer.

## Vertex buffer (graphics section)

Structure of arrays: one stream per attribute. The buffer starts with 24 u32 slot descriptors: low byte the format,
the rest the stream's offset / 2. The vertex count is not stored there; it is one more than the largest vertex
reference of the index buffer.

| slot | usual format | content |
|---|---|---|
| 0 | 0x42 | position, quantized (below); 0x63: three floats (water surfaces) |
| 1 | 0x26 | colour, RGBA bytes |
| 2 | 0x21 / 0x27 / 0x63 | normal (below) |
| 3, 4 | 0x28 / 0x42 | texture coordinates 0, 1 |
| 6, 7, 12, 13 | 0x26 | more colours / masks (peds) |
| 8, 9 | 0x25 | blend indices (8 bones as two sets of four bytes) |
| 14, 15 | 0x28 | more texture coordinates (constant (0, 1) where unused) |
| 17 | 0x84 | 16 bytes per vertex (peds; blend weights?) |
| 18 | 0x27 | tangent (10/10/10, perpendicular to slot 2's normal) |
| 23 | 0x200 | always 0x200 |

The format's high nibble × 2 is the stride (0x2x: 4 bytes, 0x4x: 8, 0x6x: 12, 0x8x: 16).

### Positions (slot 0, format 0x42)

The buffer's +0x60: three floats, the minimum per component; +0x6C: u32 `k`; +0x70: three floats, the scale per
component; +0x7C: 4.0. Each vertex has 8 bytes, read as four u16 `a b c d`:

- component 1 = `(b << 8) | (a >> 8)` (24 bits), component 2 = `(c << 8) | (a & 0xFF)` (24 bits), component 3 = `d` (16 bits)
- value = minimum + component × scale
- component 3 (16 bits) is axis `k` (the box's flattest). Components 1 and 2: k = 2 → x, y; k = 1 → z, x; **k = 0 →
  z, y** (not the cyclic y, z). k = 0 was checked on 86 files against the drawables' own bounding boxes: all 35 geometries
  with k = 0 lie inside the box only this way, 26 of them lie outside with y, z. The cyclic rule turned these geometries
  by 90°. `baller8_hi`'s rear driveshaft (vertices on bone `driveshaft_r_rotation`) stood upright, 2 m long, through
  the floor; it now runs from the gearbox (y +0.82) to the rear differential (y −1.24).

`hand_fo1_000_nude_full`: k = 1, so z, x, y; the scales are the box's extents / 2²⁴, / 2²⁴, / 2¹⁶ exactly (z 0.6709 m,
x 1.1778 m, y 0.4898 m). Vertices at UV seams (same position) carry the same low bytes.

### Normals (slot 2)

Three 10-bit fields (value / 511.5 − 1) and two bits.

- format 0x27: x, y, z
- format 0x21: an octahedral normal in the first two fields (z = 1 − |x| − |y|, folded when negative); the third field
  and the two bits hold the tangent
- format 0x63: three floats

Checked against normals computed from the triangles: median agreement 1.000 on every sample.

### Texture coordinates (slots 3, 4)

Format 0x28: two signed 16-bit numbers / 8192 (0 … 8192 is 0 … 1, room for tiling to ±4). Format 0x42: two floats.
Direct3D orientation (v down).

## Index buffer: meshlets

| offset | content |
|---|---|
| +0x00 | u32 meshlet count (bit 31 set) |
| +0x04 | u32 triangle count |
| +0x08 | u32 vertex reference count |
| +0x0C | 16 bytes per meshlet: u16, u16 (half-float bounds data), u16 first vertex reference, u16 first triangle, 8 more bytes (culling cone?) |
| then | the triangles, u32 each: three 7-bit indices into the meshlet's vertex references (bits 0–6, 7–13, 14–20) |
| then | the vertex references, u16 each: indices into the vertex buffer |

A meshlet has up to 128 triangles and at most 128 vertices. The first vertex reference and first triangle are 16-bit
and wrap round in geometries with more than 65,535 triangles (`prop_am_muscle_deviant_01a`: 549 meshlets).

## Shaders and textures

Shader group: +0x10 pointer to the shader pointers, +0x18 u16 count. Shader: +0x00 u32 name hash (the high half
reads `atem`), +0x10 pointer to the texture slots, +0x20 parameter table: u64 header (byte 1: number of texture
slots), then per parameter u32 name hash, u32 offset.

A texture slot (0x50 bytes) has at +0x30 a pointer to the texture reference: { u32 name hash at −8, u64 asset key at
+8 }. **The asset key is the texture's key in the texture pools** (`data\ttdb\*.ttpf`, `TtpfTexture.AssetKey`):
`int_toi_1_gfa_abd_detail_geo`'s keys are found in `ttdb_interiors_0_3.ttpf` … `_3_3.ttpf`, `ttdb_maps_*`,
`ttdb_terrain_*`.

| parameter hash | content |
|---|---|
| `c8e8c282` | colour (diffuse): always the first texture slot, always an sRGB format |
| `c6f46e79` | normal map |
| `1e77bf4c` | specular / material mask |
| `739e3d0d` | detail (often a 4×4 default from `ttdb_weapons.ttpf`) |

Vehicles' and peds' shaders name a placeholder in the diffuse slot (name hash `5c74c225`, asset key
`5d7a3a87cc19967d`, in no pool): the paint colour or the ped variation's texture is set at run time.

### Shader names

The shader's name hash is joaat of its name. The names are plain strings in the game's shader database,
`shaders.rpf` → `sga_xbsx_final.fxdb` (member `42609F942EC6700E.sgd5`; PS5: `sga_ps5_final.fxdb`,
`96C85103D01F8029.sgd5`). They aren't in the executable's strings. `tools/re/names/shader_names.py` hashes every
string of the databases against the hashes drawables use. It named every shader hash of the sample: 217 hashes
of 146,516 shader uses, all of them. The sample covers `levels.rpf` (also the vehicle, wheel, ped, weapon and
interior archives), `packs.rpf`, `data.rpf` and the PS5's `packs_concat.rpf`. The names are in
`data/names/gtavi/shaders.tsv`, and SparkIV ships them as `Data\GTAVI.shaders.tsv`.

| uses | hash | name |
|---|---|---|
| 11,955 | `bcf03fc1` | `standard` |
| 10,049 | `d76ad078` | `terrain_lod_grass_wetness` |
| 5,001 | `d41ddcc3` | `standard_decal_blend` |
| 3,889 | `512937b5` | `standard_dirt` |
| 3,451 | `e0b4c573` | `standard_decal` |
| 600 | `e3ba3129` | `standard_alpha` |
| 1,789 | `c5cdbdd2` | `standard_vehicle_2lyr_wheel_inst` (rims) |
| 106 | `99ad6fc9` | `standard_vehicle_2lyr_tyre_inst` (tyres) |
| 261 | `fa9cc069` | `standard_vehicle_glass` |
| 1,246 | `29648098` | `standard_vehicle_emissive_animated_bones` (lamps) |

The name says how a mesh is drawn. `*decal*` meshes lie on another surface and blend by the colour texture's
alpha: dirt, posters, litter, graffiti. `*alpha*` and `*glass*` are see-through, `*cutout*` drops see-through
texels, and `*emissive*` glows. `*looking_glass*` is a mirror, not glass. The colour textures of decal shaders carry that alpha: in
`int_toi_1_gfa_abd_detail_geo`, 50 to 100 % of their texels are see-through. The textures of `standard` have none.

### Interiors and vehicles are put together from parts

One file is rarely the whole object:

- **Interiors**: `int_toi_1_*` (in `levels\americas\interiors\instanced\int_toi_interiors.rpf`) is a room made of
  `gfa_shell` (the shell), a wall variant (`gfa_w_tiled`, `gfa_w_plaster`, `gfa_w_panel`), a floor variant
  (`gfa_f_tiled`, `gfa_f_vinyl`, `gfa_f_dated`), the fittings (`gfa_detail_geo`), and laid over them, for the
  abandoned version, `gfa_abd_detail_geo`, `gfa_abd_w`, `gfa_abd_f`, `dirt_decals_1..4`, `graffiti_*`, `mold1`,
  `paper_mess_*`. `gfa_abd_detail_geo` alone is therefore mostly dirt, stains and litter in mid-air: decal layers
  for surfaces that are in the other files. The walls of a room face inwards.
- **Vehicles**: `baller8_hi.zft` is the body with suspension, glass and interior. Bonnets, bumpers, spoilers,
  skirts and exhausts are separate `baller8_*.zft` files. **Wheels aren't in the vehicle at all.** Rims and tyres
  are shared models in `levels\americas\vehicles\vehicles_wheels.rpf` (`rim_highend_033_hi.zdr`,
  `tyre_lowpro_001_hi.zdr`, `tyre_vintage_001_hi.zdr`, `rim_bicycle_f_003.zdr` …). The game combines them by
  the recipes in `_common/wheel_sets_recipes.zmt`, `wheel_set_wheelsize_r_recipes.zmt` and others, and puts them
  on the wheel bones.

## Open

- Skin weights (slots 8, 9, 17; slot 17, format 0x42, starts with the bone index | 0x8000 in vehicles' rigid parts).
  The skeleton is read (drawable +0x18: bones at +0x28, count u16 at +0x6C; per bone 0x50 bytes: rotation
  quaternion, translation, scale, name pointer at +0x30, parent index at +0x46). SparkIV uses it to put the wheels
  on (bones `wheel_lf`, `wheel_rr`, `wheel_lm1` …).
- The fragment's other drawables (breakable parts, damaged versions); only the main drawable is read.
- Ped textures (variation `.ztd` files next to the models); vehicle paint.
- The meshlet records' remaining fields (bounds, cones), the third field of format 0x21 (tangent angle).
- The parameter names behind the hashes (not joaat of `diffusesampler`, `bumpsampler` …); the shader database
  might hold them too.
- Wheels (done in SparkIV): the standard rim and tyre are the first `rim_*` and `tyre_*` that
  `<vehicle>/vehicleinfo.zmt` (a 0DRP resource in `packs\base\data\vehicles\vehicle_metadata.rpf`) names by joaat.
  The size comes from the vehicle's far version: the wheel bone's height above its bounding box's bottom, and the
  width across its tyre. The game's own sizes are in the wheel recipes and the size tables (`_common/wheel_sizes.zmt`:
  steps of ±0.0125), which aren't decoded. Mod parts (bonnets, bumpers) and an interior's parts aren't put
  together yet.
