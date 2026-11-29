# RDR2 name tables

Names for RDR2 hashes that the RDR2 names database (RAGE-StringsDatabase, shipped as `src/SparkIV/Data/RDR2.sivs.br`)
does not have, found by SparkIV research. Same columns and statuses as `data/names/gtavi` (see its README); `bank` is
the RDR2 archive path from the game folder.

| File | Contents | Shipped as |
|---|---|---|
| `audio.tsv` | audio stream (AWC track) names; id = `joaat(lower-case name) & 0x1FFFFFFF` | `src/SparkIV/Data/RDR2.awc_names.tsv` (`hash<TAB>name<TAB>status`, written by hand for now) |

## Evidence tags (in addition to the GTA VI ones)

- `stem-state`: all streams of the family undo (joaat run backwards over their number) to the same inner state, and
  the name's stem hashes to exactly that 32-bit state. A random stem matches with odds of about 1 in 4 billion per
  candidate; the search that found `AMBUSH_WARNING` expected 0.29 chance stems in total.
- `family:N`: N streams of the bank, numbered consecutively, share that stem.
- `listened@game:archive/bank`: someone listened to the stream and the sound fits the name (details in `note`).

## How families are found from hashes alone

A track id is `joaat(name) & 0x1FFFFFFF`. joaat can be run backwards: the finalisation and each character step are
invertible (only the top 3 bits of the final state are unknown, 8 ways). Undoing a number suffix (`_1`, `_01`, `_001`)
from every unnamed id of a bank gives, per id, the inner state just before the number. Ids that reach the same state
belong to one numbered family, and the numbers say their order (`tools/re/names/awc_families.py <ids.txt>`). Then only the stem has to be found: every candidate
stem is tested against that one 32-bit state (on the GPU: `tools/re/gtavi_script/gpujoaat.cs`, finalize off).
