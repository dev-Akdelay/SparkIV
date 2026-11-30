# DecompilerCheck

Regression checks for the GTA VI script decompiler (`src/RageLib/GtaVI/Scripting/ScriptDecompilerVI.cs`). Not part of
the app; run it before and after changing the decompiler.

```
dotnet build tools\DecompilerCheck -c Release
```

## Test cases (no game files needed)

```
DecompilerCheck cases [folder] [--update]
```

Every `cases\<name>.in.txt` holds made-up functions in the form the decompiler writes them before its text passes
(jumps and labels, stack temporaries `s0`, …). They go through the passes (`ScriptDecompilerVI.RunTextPasses`) and are
compared with `<name>.out.txt`. `--update` writes the outputs instead: read every changed output and check by hand
that it still means the same as its input before committing it. The cases contain no game code.

## All scripts of a game

```
DecompilerCheck scripts <folder of .zscript files> <game executable> [--dump <folder>] [--compare]
```

Decompiles every `.zscript` of the folder (exported with SparkIV, e.g. the story scripts and their libraries), with
the libraries they import from the same folder, and reports:

* lines, functions, the share of functions without `goto`, gotos, labels, unresolved stack slots (`?`), functions
  that failed;
* structural checks: jumps to labels that do not exist (9 known, older than the text passes), `else` without its
  `if`, `break` outside a loop or switch, unbalanced braces, statements right after a jump in the same block;
* `--compare`: everything again with the merged-value passes off. Those passes only move and copy code, so every
  function must call the same functions both ways.

The exit code is 1 when a check finds more than the known problems. `--dump` writes the decompiled scripts.

State on 2026-11-30, evening (745 Xbox story scripts): 15.83 M lines, 569,543 functions (97.7 % without goto),
78,286 gotos, 32,340 labels, 2,194 unresolved stack slots, no failures; checks clean (415 lines after a jump left).

```
DecompilerCheck underflows <folder> <exe>     where the "?" come from (instruction, inferred effect before it)
DecompilerCheck opcode <folder> <exe> <n>     operands of an opcode and what follows it
```

Environment switches for comparisons: `SPARKIV_NO_GOTO_PASSES`, `SPARKIV_NO_VALUE_PASSES`, `SPARKIV_NO_BLOCK_BREAKS`,
`SPARKIV_NO_READABILITY`, `SPARKIV_NO_LOCAL_NAMES` (`=1` turns the passes off).
