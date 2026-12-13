# Changelog

Versions follow [Semantic Versioning](docs/versioning.md); 1.0 will be the first version that fully supports GTA IV (PC). SparkIV shows this file in Settings → About, and after an update the part of the new version.

## v0.9.0-alpha.13 – 2026-12-13

> **Grand Theft Auto VI support is highly experimental. None of its features are finished.** Expect files that don't open, wrong names, wrong or missing textures, models and sounds, decompiled scripts that aren't right and saves the game doesn't take as expected. GTA VI archives (Xbox Series and PlayStation 5) are read-only: edit mode is not available for them.

### GTA VI: save games (new)

- "GTA VI saves" in the main window's bar opens the save editor: the save slots, the player profile and the settings, read and written with all their checks. Before SparkIV replaces a save, it backs it up.
- "Play a mission": choose a story mission from the list (title, chapter and description as in the game, in the game's language), and SparkIV makes a save that starts with it, in a free slot. It works forwards and backwards, also from a save made at a mission's start. Missions before the one chosen count as played, the ones after it as not played. The rewards of the missions skipped this way are not given.
- "Story progress" lists the story missions by chapter with their state, and the other missions and activities the save keeps. Expert tabs show the story flags and every block of the save.
- Not possible yet: the last missions of the story, where a choice made earlier decides the way. The story summary in the pause menu and the percentage of a new save are right once the game has saved again.
- It needs the game's executable (`game_scarlett_master.exe`); the story missions also need the game folder (Settings).

### GTA VI: interactive music (new)

- The score banks (`audio.rpf\sfx\Core.Score.rpf`) hold every mission's music as stems. "Play as interactive music" in a score bank's menu, or the music chunk of the audio metadata, opens a music player: pads for the moments of a mission, changes on the next bar or beat as in the game, follow sections, lanes with zoom and jumping, a mixer with meters, faders, pan, mute and solo per stem, and stereo, 5.1 or 7.1 output.
- "Mission flow": the music events the mission scripts trigger, in their order, with the mission stage that starts them; where the game's state decides, the player offers both ways.
- Loops are seamless.
- Command line: `export … --as music` writes a WAV per section, `--as music-text` lists a score bank's sections, stems and events.
- Xbox Series and PlayStation 5.

### GTA VI: names

- 4,821 track names of the player speech (Jason's and Lucia's voice banks): player speech goes from 23 % to over 39 % named. Each voice bank holds the tracks of a range of first letters (`_ac`: A to C …); names outside a bank's range are no longer shown.
- 1,053 mission stage names, shown in the music player's mission flow.
- 272 names for save keys, story flags and mission ids.

### Everything else

- File list: "Copy path" in the context menu gives the full path, from the folder or archive on disk through every archive in archives to the file.
- Debug builds are a window program again; their command line is `SparkIV.Cli.exe`. Release builds are unchanged.
- The program files name their publisher and copyright (Properties → Details).
- Updating from alpha.12 downloads the full package once; there is no delta package for this version.

### Tested before this release

- GTA VI, both builds: every archive (2,550 on the Xbox, 2,556 on the PS5) and every texture, model, audio bank, audio metadata file and text database opened, and the start of every one of the 1.6 million audio streams decoded. The results are the same as for alpha.12; the known gaps remain (1,387 Xbox pool textures need parts of the BCPack codec that SparkIV doesn't decode yet, 341 short Opus streams of the police dispatch don't decode).
- Scripts: all 745 story scripts decompiled on both builds, with the same text on both.
- Interactive music: all 243 score banks of the music exported as music (2,594 WAV files, Xbox) and as text on both builds, with the same text on both; the music player opened from a score bank.
- Save editor: saves moved forwards and backwards in the story, also from a save made at a mission's start; in each the chosen mission was the next one.

## v0.9.0-alpha.12 – 2026-12-06

> **Grand Theft Auto VI support is highly experimental. None of its features are finished.** Expect files that don't open, wrong names, wrong or missing textures, models and sounds, and decompiled scripts that aren't right. GTA VI archives (Xbox Series and PlayStation 5) are read-only: edit mode is not available for them.

### Command line (new)

- SparkIV runs without its window when it is started with a command: `list`, `info`, `extract`, `export`, `show`, `wav`, `import`, `replace-texture`, `games`. A path goes on into archives as if they were folders, also into archives in archives, with `*` and `?` for names. `SparkIV help` lists the commands, [docs/command-line.md](docs/command-line.md) explains them. Thanks to dot-mike, whose command line script decompiler (#165) started it.
- It uses the window's own code: `export` writes what the viewers export (textures as PNG, audio as WAV, models as OBJ or SMD, scripts, metadata and text tables as text, shaders, web pages), `extract` and `import` do what Export, Import and Save do, with the same keys, backups and read-only archives.
- SparkIV.exe is now a console program, so a terminal waits for a command and gets its output and exit code. Windows 11 24H2 and later give the window no console; older Windows show one for a moment when SparkIV starts.

### GTA VI: scripts

- A fifth view, "Types": the script's type table with each type's interfaces, methods and vtable slots, types of the imported libraries resolved through the imports. First written by dot-mike.
- Scripts extracted by other tools without their resource header (`.#script`) open in the script viewer and are found as libraries.
- The decompiler jumps far less: over the 745 story scripts the gotos went down from 66,139 to 38,888 (−41 %), and 98.7 % of all functions have none. Hash switches (the dialogue dispatchers) become one `switch` instead of range blocks of small ones, the state machines of the scripts' components get their blocks inside their cases, code after a `switch` moves into the cases that reach it, the same statement at the end of every branch runs once after them, and values left over on the stack are dropped.
- Fixed: two cases where a hash switch sent a value to the wrong code (a value that the game handled in an `else` went on past it).
- 4,129 more hashed script names (texts, types, fields, methods, programs) and 4,459 more native names (4,721 in total) from the lists of the [OpenRage](https://github.com/ragetools/openrage) project, used with its permission. They are marked as unconfirmed; where OpenRage names something differently, SparkIV keeps its own name.

### GTA VI: new file types

- Parsed data (`.zmt`, `.pmt` on the PS5) as XML: the 1,012 shop and location setups of `script.rpf\…\parseddata_final.rpf` (barbers, bars, Ammu-Nation, clothing stores, tattoo scenes, vehicle charge points …), as the source XML was or as a generic tree of nodes and parameters.
- Anim script data (`.zasd`) as foldable text: the vehicle, prop and rig setups the anim script reads, grouped by type, with the model names.
- File type code 92 is `.iasf` on both builds, as the game's executable names it (the Xbox build showed `.zasf`).

### GTA VI: audio

- SparkIV reads the game's own list of audio banks, which the game stores encrypted, from the files of both builds. Banks get their names even where SparkIV's name list has none. The audio metadata viewer (`.rel`) shows the list in a "Wave banks" tab.
- Opus sounds keep their full length: sounds that end in stored silence were cut short (some music intros by 20 seconds).
- Loop points: the track list shows where a sound loops ("loops from 0:01.791"), playback with Loop repeats from there, and WAV exports carry the loop point.
- 454 more track names: radio idents and jingles, club transitions, elevator music, some props and ambience.

### GTA VI: file names

- 516 names in the parsed data (301 of them confirmed file names), 39 vehicle part bones, 29 file names from OpenRage.

### Everything else

- Text viewer: selected text highlights its other places in the document, as in Visual Studio Code.
- The taskbar's "Close all windows" closes every SparkIV window; the main window used to stay open.
- GTA VI: the first archive opens at once, as SparkIV prepares it while the game folder is shown (`audio.rpf`: 1.7 s → 10 ms).
- Credits: the OpenRage project and dot-mike in the README and in Settings → About.

### Tested before this release

- GTA VI, both builds: every archive (2,550 on the Xbox, 2,556 on the PS5) and every texture, model, audio bank, audio metadata file and text database opened, and the start of every one of the 1.6 million audio streams decoded. The results are the same as for alpha.11; the known gaps remain (1,387 Xbox pool textures need parts of the BCPack codec that SparkIV doesn't decode yet, 341 short Opus streams of the police dispatch don't decode).
- The command line over whole archives, without a failed file: GTA VI `data.rpf` (24,194 files written) and `textures.rpf` (4,604), all 745 story scripts in every form on both builds, GTA IV `vehicles.img` (2,485), `script.img` (1,098) and the text tables; WAV export for GTA VI and RDR2; `import` and `replace-texture` on copies of game files.
- The window's exports that now share their code with the command line (Export, Export all, Export as WAV, textures, text tables, shaders, the script views) write the same files as the command line.

## v0.9.0-alpha.11 – 2026-12-04

> **Grand Theft Auto VI support is highly experimental. None of its features are finished.** Expect files that don't open, wrong names, wrong or missing textures, models and sounds, and decompiled scripts that aren't right. GTA VI archives (Xbox Series and PlayStation 5) are read-only: edit mode is not available for them.

### GTA VI: file names

- Almost every audio bank has its name now: 1,818 more, among them all 254 banks of the mission music (`sfx\Core.Score.rpf`, e.g. `justice_rubbersun_032025_master_rob_boat.awc`), the peds' voices and the vehicle engines. The game stores these names encrypted. Of the 6,705 banks in `audio.rpf`, 7 are still unnamed.
- 651 more language files (`.zldbmt` in `data\lang\*.rpf`) have names: they are named after the peds' voice banks.

### GTA VI: tested before this release

- The program is the same as in alpha.10; only the list of names changed. Both builds were tested again with the new list: every archive, texture, model, audio bank, audio metadata file and text database, and the start of every audio stream. The results are the same as for alpha.10.

## v0.9.0-alpha.10 – 2026-12-04

> **Grand Theft Auto VI support is highly experimental. None of its features are finished.** Expect files that don't open, wrong names, wrong or missing textures, models and sounds, and decompiled scripts that aren't right. GTA VI archives (Xbox Series and PlayStation 5) are read-only: edit mode is not available for them.

### GTA VI: scripts

- The decompiler is more often right. Fixed: a value read before an assignment and used after it was printed with the new value (`arr[i++] = arr[j++]` in list helpers, ring buffers, sort loops; 361 scripts); arms of an outer `switch` printed inside an inner one; the `break` of a hash comparison running into the next case; 2,416 lines with misplaced brackets (`p->q_110)->m07(x != 0`); case values containing `&&` or a `:`.
- The pseudo-code is shorter and closer to what was written: `do … while` loops, `continue` inside a `switch`, early returns, declared types for locals and parameters (`float`, `bool` …), functions that only other code calls, struct copies, temporaries and repeated tests folded into the code that uses them, and calls whose result nobody reads shown as plain calls. Over the 745 story scripts there are at least 15 % fewer gotos than in alpha.9, and 98 % of all functions have none.
- A decompiled script's header shows its name code, program version and the size of its statics.
- Natives checked in the running game: the clock, date, wanted level, entity position, heading, forward vector and LOD distance natives are confirmed, `SET_ENTITY_COORDS` among them (it takes effect at the game's next update). `0xA3D9B69F43D36D80` is `GET_HASH_OF_THIS_SCRIPT_NAME`. 262 native names ship, 32 of them confirmed.

### GTA VI: audio

- Music plays while it is decoded: the hour-long end credits start at once. Loops are seamless and tracks have their exact length (the encoder's run-in is dropped).
- Surround: music channels that belong together (`_FRONT_L`, `_REAR_R`, `_LOW_END` …) play as one track, each channel on its own speaker or mixed down to stereo (switchable while it plays); the WAV export keeps the channel layout.
- "Export all as WAV" in the audio viewer writes every track of a bank; "Export as WAV" in the file list converts the selected banks or folders, nested archives included. Music that loops gets a loop marker (`smpl` chunk) that samplers and audio tools understand.
- Fixed: stereo Opus tracks (the score music and others) showed twice their length.

### GTA VI: file names

- About 180 more audio bank names (phone ringtones, mission complete stingers, loading screen music, the respawn music, props, vehicle clatter, ambience …) and 3,460 more track names (8,505 in total).
- 112 more file names: 34 story scripts, 26 script layouts, 41 waypoint recordings and 11 animation scenes. The waypoint and scene names are confirmed by a second hash: the scripts pass the name's joaat hash. 393 script names are now verified by the name code in their header.
- Shader databases show as `.fxdb`, the game's own name, instead of `.sgd5`.

### GTA VI: tested before this release

- Both builds again: every archive (2,550 on the Xbox, 2,556 on the PS5) and every texture, model, audio bank, audio metadata file and text database opened, and the start of every one of the 1.6 million audio streams decoded; the 745 story scripts decompiled with the regression checks.
- Known gaps: as in alpha.9, 1,387 of the Xbox's pool textures need parts of the BCPack codec that SparkIV doesn't decode yet (all open on the PS5). 341 short Opus streams (police dispatch lines, the same in both builds and in alpha.9) don't decode.

### All games

- An error nothing caught no longer closes SparkIV: it shows in the message bar and goes to `%LOCALAPPDATA%\SparkIV\errors.log`. A failed "Export original" (no access, disk full) is a message in the viewer.
- A texture pool (`.ttpf`) copied out of the game folder opens without choosing a game. Thanks to lespretendgam1ng-dev for this (#163).

## v0.9.0-alpha.9 – 2026-11-30

> **Grand Theft Auto VI support is highly experimental. None of its features are finished.** Expect files that don't open, wrong names, wrong or missing textures, models and sounds, and decompiled scripts that aren't right. GTA VI archives (Xbox Series and PlayStation 5) are read-only: edit mode is not available for them.

### GTA VI: PlayStation 5

- The PS5 version and the Xbox version support the same features: every GTA VI feature in this release works for both.
- The PS5 version opens: choose the folder with `eboot.bin` (a decrypted dump). SparkIV reads the keys from it as from the Xbox game, and every archive opens with its file names, the PS5's `_concat` archives included. PS5 files carry their own extensions (`.ptd`, `.pmt` … instead of `.ztd`, `.zmt`). A folder whose `eboot.bin` isn't GTA VI's is turned down.
- Textures (pools and `.ptd` dictionaries), audio banks, language files, audio metadata, name tables and videos work as on the Xbox. Scripts (`.pscript`) decompile with the constants and native hashes read from `eboot.bin`: all 745 story scripts give the same text as on the Xbox. The shader databases open (17,331 shaders and 912 effects); their AGC programs export as `.sgaprog`. 4,209 PS5-only files have names, among them the archives of the PS5's bvh8 packs.

### GTA VI: 3D models

- Models (`.zdr` / `.pdr`), model dictionaries (`.zdd` / `.pdd`) and fragments (`.zft` / `.pft`) open in the model viewer, with every level of detail, the parts to show and hide, and the textures from the game's texture pools (the first model takes a few seconds while SparkIV reads the pools' lists). "Export model…" writes Wavefront OBJ (with an MTL file and the textures as PNG, for Blender, 3ds Max and others) or SMD.
- The meshes show their shaders' real names (all 217 the models use, found in the game's shader database). Decals (dirt, posters, litter, graffiti), glass and other see-through materials are drawn by their texture's alpha, cut-out materials lose their see-through texels, and lamps glow; the OBJ export marks such textures as opacity maps (`map_d`).
- Vehicles get their wheels: GTA VI keeps rims and tyres as shared models in `vehicles_wheels.rpf`, so a vehicle's file has none. SparkIV takes the vehicle's standard rim and tyre from its metadata, sizes them to the vehicle's far version and puts them on the wheel bones; the **Wheels** button (GTA VI vehicles only, on by default) hides and shows them. Where the paint is chosen at run time, the body is a neutral grey with its badges and markings.
- Fixed: parts turned by 90° (geometries packed with axis code 0; `baller8_hi`'s rear driveshaft stood upright through the floor); 15 terrain models (`*_hd`) that didn't open.
- Good to know: GTA VI builds rooms and vehicles from several files. A room is a shell plus wall, floor, fittings and dirt layers; a vehicle's detailed body (`baller8_hi.zft`) and its far version (`baller8.zft`) are separate files. Not yet: skinning (animated poses), a fragment's breakable parts, the peds' skin textures (chosen at run time).

### GTA VI: audio

- Three more stream formats play and export. XMA2 (Xbox: vehicle engines and other loops) and MP3 (the same sounds on the PS5) are decoded by SparkIV's own C# ports of FFmpeg's decoders; checked against each other, the two builds' versions of a sound line up exactly in time and length and are practically the same signal (correlation 0.9996). 32-bit float PCM (Xbox) plays too.
- New: a viewer for the audio config files (`.rel` in `audio.rpf\core.metadata.rpf`: sounds, game objects, curves, categories, mixer, music, speech …): all objects with type filter, search (name, hash or `#number`) and sortable columns; the selected object's decoded fields (sounds with the bank and track they play, the sounds they combine, sound sets with their entries); the objects it refers to and the objects that use it, clickable; an overview tab; "Export as text". About 1,300 objects and 450 sound-set entries have names. The metadata files have their real names (`config\sounds_common.dat166.rel` …), and their name tables (`.nametable`) open as text.
- Many more sound tracks have names: matched with RDR2's track names (`GROWL_01`, `ANGRY_02` …), 791 found through sounds several banks share (dogs, birds, horses, furniture, clothes, vehicle engines), 395 more sound effects (`BEAR_SCREAM_04`, `PARACHUTE_DEPLOY_02` …) and 67,115 of the 388,154 ped voice lines (`GENERIC_GREET_01`, `GREET_LUCIA_01` …). About 3,000 bank names are verified by a second hash the sound metadata stores; 13 track names that turned out wrong are no longer shown.
- Fixed: large files that store some 64 KB parts uncompressed unpack completely (`sounds_common.dat166.rel` came out as only its first 64 KB).

### GTA VI: file names

- SparkIV ships the names of about 1,000,000 files, so almost every file has its real name. Many of them were found by reditec and Midget; the list is partly based on the GTA6-StringsDatabase by the OpenVI-CE team (used with written permission from i64_re). Archives open quickly on the first start: SparkIV no longer searches all game files for names first.
- Every file's details say how sure its name is: confirmed (the name is also a string in the game data), verified (the path hash matches) or likely (the hash matches, but only a list with many brute-forced names has it). Names that aren't confirmed can be marked: likely in yellow, guessed in yellow italics, with a legend and a tooltip (Settings → Names). The marks are off by default, also where an earlier version had saved them as on. Names no longer carry a "?".
- A file's extension comes from the type the archive stores for it, not from a name list's guess: metadata files show as `.zmt` instead of `.bin` or `.psin`, `navmeshes_swaps` no longer as an archive, `alligator.awc` no longer as `alligator.awc.bin`, and files of unknown type have no made-up `.bin`. The sound archives in `audio.rpf\sfx` show with the game's own capitals (`Core.RadioStation.flash_fm.rpf`).

### GTA VI: scripts

- New: a script decompiler for GTA VI. Compiled scripts (`.zscript` on the Xbox, `.pscript` on the PS5) open in the script viewer with four views: **Decompiled** (readable pseudo-code), **Disassembly** (every instruction), **Natives** (the game functions the script calls) and **Summary**. GTA VI's script bytecode is encoded per game build; SparkIV reads the constants it needs from your game executable, so nothing of the game ships with it, and the game executable must be in the folder you open.
- The pseudo-code shows the scripts' object structure: methods are named `Type::Method`, `this` and declared parameter names are used, objects are built as `new T(a, b)`, and the libraries a script imports (`shared`, `native`, `scriptbase` …) are found in the neighbouring archives and decoded with it. Hashed strings and 64-bit keys show as their names where SparkIV knows them. It is meant for reading and can't be compiled back.
- SparkIV ships 261 native names, each with its confidence and source, so the decompiler shows them without a `natives.json` of your own (one in `%LOCALAPPDATA%\SparkIV` or next to the game executable still overrides single names). Most were read off how the story scripts use them (`GET_GAME_TIMER`, `TASK_ENTER_VEHICLE`, `SET_PED_COMBAT_ATTRIBUTES`, `_START_CONVERSATION` …), some because RDR2's scripts call them with the same values (`DISABLE_CONTROL_ACTION`); named natives make up well over half of all native calls. Most are guesses and show in yellow italics. Two natives shown as `native@…` now have their hashes.
- The decompiler writes about two thirds fewer gotos: switches on hashes, if/else and loops are rebuilt, and `typeof(...)` shows instead of tiny float numbers.

### GTA VI: tested before this release

- Every archive and every texture, model, script, audio bank, audio metadata and text database of both builds was opened, and every XMA2, MP3 and float audio stream decoded in full. Fixed along the way: empty texture dictionaries (`level_design.ztd` and 8 more) open as empty instead of failing.
- Known gaps: on the Xbox, 1,387 of 357,115 pool textures (0.4 %) need parts of the Xbox BCPack texture codec that SparkIV doesn't decode yet (BC7, BC6H, some history entries); the PS5 build has these textures without BCPack, and all of them open. Two audio entries in `core.resident` have no audio data at all (the same in both builds).

### Red Dead Redemption 2

- The script archives (`script_rel`, `script_mp_rel` in `update_2.rpf`) and the other archives with the keys 0xC0 and 0xC5 open: SparkIV had filed two keys under the wrong number. Existing setups are corrected automatically, without starting the game again.
- Sounds in audio banks (`.awc`, Vorbis) play and export as WAV, with the track names of the RDR2 names database (`ON_FIRE_01`); the alligator's seven underwater bubble sounds are named.

### All games

- Audio player: tracks are listed alphabetically; tracks known only by their hash come last.

## v0.9.0-alpha.8 – 2026-11-25

- GTA VI: the shader databases in `shaders.rpf` (`.sgd5`) open in a new viewer: every shader with its stage, shader model, size and hash, and the effects with their techniques and the shaders of each pass. Shaders export as `.dxbc` files (DXBC containers with DXIL, e.g. for `dxc -dumpbin`), one, several or all at once, with the effects as a text file.
- The hex view opens large files (hundreds of MB) right away: it loads the part shown.
- GTA VI: large compressed files (such as the shader pack in `shaders.rpf`) unpack completely; only their first 64 KB came before.

## v0.9.0-alpha.7 – 2026-11-25

- New (experimental, read-only): **Red Dead Redemption 2** (PC). SparkIV opens its RPF8 archives with the file names of the RAGE-StringsDatabase; a one-time setup assistant reads the archives' keys from the running game and keeps them on your PC.
- New (experimental, read-only): **Grand Theft Auto VI** (Xbox Series). SparkIV opens its RPF9 archives, also archives inside archives (multi-GB ones read in place). The cipher is read from the game's own executable; nothing secret is part of SparkIV.
- GTA VI: encrypted files are decrypted and compressed ones unpacked, so XML, metadata (PSIN) and resources open as their real content.
- GTA VI: file and folder names are recovered from the paths' hashes, using the game's own strings; an optional name list (`file_list.tsv` in the game folder or in `%LocalAppData%\SparkIV`) adds more. Files whose name is not known yet are in an "(unnamed)" folder, with their type as extension.
- GTA VI: textures (`.ztd`) open in the texture viewer, with all mipmap levels, zoom, channels and PNG export.
- GTA VI: the texture pools (`data\ttdb\*.ttpf`) open like a folder: every texture as a `.dds` file that opens in the texture viewer. Pool textures stored in some Xbox BCPack formats (some BC7) can't be read yet; they are in a folder of their own.
- GTA VI: audio (`.awc`) opens in the audio viewer: Opus and PCM tracks play and export as WAV, also the radio stations in stereo; the stored data of every track can be exported.
- GTA VI: subtitle and text databases (`.zldbmt`) are unpacked, so their text can be read in the hex view.
- The texture viewer and the audio viewer are the same for every game: GTA IV's `.wtd` and `.ivaud`, GTA VI's `.ztd`, `.ttpf` textures and `.awc`. The texture viewer also opens `.dds` files.
- Edit mode is off for Red Dead Redemption 2 and GTA VI: writing their archives is not tested yet.
- SparkIV may only be used for offline modding. It says so once at the first start, in NOTICE.txt and in Settings → About ("Notice on use").
- The main window has one "Choose Game" button, which opens the game selector, instead of one button per game.
- New setting "Texture filtering" for the 3D views, like the game's (Tri-Linear, Anisotropic x2 to x16; default Anisotropic x16).
- New setting "Smooth edges" for the 3D views (on by default).
- Lots of bug fixes, mainly in the cutscene viewer:
  - Street lamps (also the ones that can be knocked over) have their glow and light, and traffic lights show the glow of their current colour, switched by the game's clock.
  - The map's smoke plumes and steam are shown and lit as in the game.
  - Vehicle headlamps are drawn as in the game.
  - Lamps: 8 lamp shadow maps as in the game, all of a section's cutscene lights are used (not only the 8 strongest), map spotlights are as wide as in the game, and floodlights no longer appear twice.
  - Glass lamp globes no longer show speckles and are lit by the lamps' cones of light as in the game.
  - Characters: the inner faces of clothes no longer show (hi-vis vest), sleeves, arms and necks twist as in the game, hair fades into the skin as in the game, and their materials no longer mirror the surroundings wrongly.
  - Lamp back plates and other mirroring materials are no longer too bright.
  - Surfaces without a texture are black, as in the game.
  - The morning and night sky are no longer too dark, and the clouds look as in the game.
  - The water's mirror fades into the distance, and the swell moves with the game's clock as strongly as in the game.
  - Depth of field and the fog's colour are closer to the game; far versions of buildings no longer light the scene.
  - Glows that blend over the picture (the credits, night windows) fade into the distance as in the game, and far night windows show from the same distance as in the game.

## v0.9.0-alpha.6 – 2026-11-06

- Cutscenes, models and animations are now drawn by SparkIV's own Direct3D 12 renderer instead of a web page: much smoother playback (also in busy scenes like the intro's harbour), faster loading, and a picture closer to the game.
- Cutscenes: playback no longer jumps back and forth after pausing and resuming; the picture follows the sound smoothly.
- Cutscenes: a cutscene's .wad file opens in the cutscene view with just its section, with its models, place, sound and subtitles.
- Cutscenes: the night sky has its stars and the galaxy, and the clouds drift with the time of day.
- Cutscenes: the cutscene's own lights and the lamps around light the scene as in the game; lamps inside buildings only shine out where a door or window is near.
- Cutscenes: glowing signs fade into the haze in the distance, car and ped glass is lit as in the game, and worn props such as glasses always show.
- Cutscene view: in the free view the cutscene's camera is shown again, the background choice works again, and the Fit button is gone.
- New "Open file" button (Ctrl+O) opens a single file from disk.
- Models: vehicles that showed nothing (e.g. dukes.wft) open again.

## v0.9.0-alpha.5 – 2026-11-04

- Cutscenes: the intro starts at 05:15 and its clock stands still, as in the game.
- Cutscenes inside interiors are lit as in the game: room lighting blends through doors and windows, lamps light only from visible rooms, and glowing lamps, posters and rugs are lit like the walls under them.
- Cutscenes: taxis whose lights the mission turns on show their red tail light.
- Cutscenes: scenes with many lamps draw a little faster.
- The cutscene view shows the frames per second while playing. SparkIV-fps.log (next to SparkIV.exe) records where a cutscene's frame rate drops below 30, with section and frame, and its lowest and highest rate.

## v0.9.0-alpha.4 – 2026-11-02

- Cutscenes (highly experimental): the viewer shows a running time of day that follows playback, also when rewinding. The start time can be set from the top bar, and "Lock time" keeps the clock and the clouds at it. So far cutscenes were tested mainly at noon, so other times of day can look noticeably wrong and will take a lot more work.
- Cutscenes: switching between sections and seeking no longer stutter or flash, loading is much faster and uses far less memory.
- Cutscenes: busy scenes (the intro's harbour) play much more smoothly.
- Cutscenes: scenes whose sections play in different places (the intro: the ship, then the harbour) show each section in its own place.
- Cutscenes: scenes that start inside but are filmed outside (the intro on the ship's deck) show the city's skyline.
- Cutscenes: subtitles of cutscenes made of several parts (the intro) appear at the right moment.
- Cutscenes: faces move like in the game (expressions, smiles, lip shapes).
- Cutscenes: shoulders, forearms and necks twist as in the game.
- Cutscenes: the sky and the sea are as bright as in the game after noon; water, sky and sun shadows are closer to the game.
- Cutscenes: clouds in The Lost and Damned's cutscenes, and the haze's colour as in the game.
- Cutscenes: lamps have their soft glow (coronas), lamp glass glows as in the game, and windows mirror their surroundings.
- Cutscenes: the pier lamp globes no longer show as dark balls against the sky, and the glow of a lamp right next to the camera shows.
- Cutscenes: more surfaces shine in the sun as in the game, and walls and floors show their bumps.
- Cutscenes: surfaces facing away from the camera are lit as in the game.
- Cutscenes: buildings and props are drawn as far as in the game at the highest view distance, and more of the distant city shows in the background.
- Cutscenes: one-sided map surfaces (plant leaves) are no longer drawn from behind; lattice railings stay solid from afar.
- Cutscenes: car and boat interiors no longer show a grey shine on their seats.
- Cutscenes fade in and out as long as in the game.
- Models: vertex colours no longer have red and blue swapped (shading of buildings, vehicles and characters).
- Textures: decoded at their full brightness (they were up to 3 % too dark).
- The changelog shows each version's release date.

## v0.9.0-alpha.3 – 2026-10-28

- Cutscenes: the water mirrors as in the game – far buildings only, no ground, broken up by its waves.
- Cutscenes: the water's waves are there from the start, breaking up its mirror as in the game.
- Cutscenes: the sky is no longer too white and the clouds no longer pink.
- Cutscenes: depth of field also blurs the foreground, and the picture is softened as in the game.
- Cutscenes: lamps light walls and rooms as in the game (bc_3's granite wall, Bernie's flat).
- Cutscenes: see-through glass shows its reflection as in the game (Bernie's glass table).
- Cutscenes: cutscene lights light faces as brightly as in the game.
- After an update, SparkIV shows what's new right away.

## v0.9.0-alpha.2 – 2026-10-26

- Cutscenes: vehicle windows are no longer drawn twice (bright streaks on car glass).
- Cutscenes: lamps of other floors no longer light through the floor.
- Cutscenes: see-through lamp shades no longer glow.
- Cutscenes: shiny surfaces outdoors no longer mirror too much sky.
- Cutscenes: ceiling spots' lenses light up whole, as in the game.
- Cutscenes: lamps show their cones of light in the air, as in the game.
- Cutscenes: lamp shadows on peds' clothes follow their folds, as in the game.
- Cutscenes: peds' normal maps work again (folds and marks on clothes, as in the game).
- Settings → About shows this changelog; after an update SparkIV offers to show what's new.

## v0.9.0-alpha.1 – 2026-10-24 (WinUI version, reditec)

- New WinUI 3 app on .NET 10.
- Installer; SparkIV updates itself from the GitHub releases.
- New logo, replacing the GTA IV icon.
- New viewers for models, animations, cutscenes and collision; the audio viewer can play and export multichannel banks.
- Removed components that were closed or licensed incompatibly with the GPL (ragezip.dll, Model3DViewer, the old WaveOut player).

## v0.8.56 – 2020-04-08 (Beta)

- Fix Update checker returning old version.

## v0.8.52 – 2020-04-05 (Beta)

- Added the support for GTA IV (Complete Edition) v1.2.0.32 (for Steam and non-Steam versions).

## v0.8.1 – 2019-01-02 (Beta)

- Added partial Darg & Drop support.
- New update system.
- Improved support for **GTA IV** ***1.0.8.0*** & **EFLC** ***1.1.3.0***.
- Added fallback folder browser dialog for selecting game folder if the ***registry path*** was deleted.
- Added file deleting ability by clicking (***Delete Key***) in the keyboard.

## v0.8.0 – 2019-01-01 (Beta)

- New icons
- Support for GTA IV 1.0.8.0 & GTA EFLC 1.1.3.0
- Windows 10+ Support
- New style
- Fixed some bugs
- Initial drag & drop support (WIP)
- Fix checking for updates not working
