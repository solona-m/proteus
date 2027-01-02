# Proteus

Guidance for AI coding agents working in this repository. This file
(`AGENTS.md`) is the canonical copy; `CLAUDE.md` imports it via `@AGENTS.md` so
Claude Code (and its sub-agents) load it, while other tools that read
`AGENTS.md` directly still see one source of truth. Keep it lean — as the
instruction count grows, instruction-following quality degrades across *all*
instructions. Deep detail belongs in `docs/` (including `docs/adr/`) and the
code — this file is the map, not the territory.

## Rules — non-negotiable

These apply to **every** agent — the main agent and any sub-agents it
invokes. Nothing enforces them automatically; following them is your
responsibility.

1. **Use the project's canonical commands.** Build, run, stop, and test only
   through the documented commands (see *Commands*). If a wrapper exists
   (`make`/`just`/an npm script/…), do not invoke the underlying build tool
   directly — the wrapper may add serialisation, environment setup, or safety
   the raw tool skips. If a needed capability has no command, STOP and report
   the gap (Rule 2) rather than substituting raw shell.

2. **If a command or tool fails — or succeeds without doing what it should —
   STOP and report it; never silently work around it.** Give the user the exact
   step (command or tool call) and its full output, then wait. Do **not** retry
   with different flags/ports/tools or skip the step. Surfacing the problem is
   expected, not a failure on your part.

3. **Feature work always runs on its own branch off `test`, in its own
   worktree.** This is standing permission: don't ask. At the start of every
   feature, before planning, create a new branch from `test` in a new worktree
   (`EnterWorktree`), even if the session started on another feature branch.
   Then run `git submodule update --init --recursive` in it. Commit only there;
   never commit feature work directly onto `test` or `main`. At the end,
   after the review (Rule 4), merge the branch back into `test` locally from
   the primary checkout. Outside of that, don't switch the primary checkout's
   branch without asking (restoring a file with `git checkout -- <path>` is
   fine).

4. **Get reviewed before merging; never push unless asked.** Work is merged
   into `test` locally only after a passing `code-critic` review of the current
   commit — no unresolved critical issues. Any commit made after the review
   requires a re-review. There is no pre-push hook; never `git push` or open a
   PR unless the user asks. Dependabot and contributor PRs are the exception:
   they are merged on GitHub — Dependabot's minor/patch ones automatically once
   CI passes (see `.github/dependabot.yml`), so pull `test` before merging into it.

5. **Every build meant for the game is loadable there.** Bump
   `Plugin.BuildNumber`, build Release, and copy the output to
   `E:\repos\Proteus\Proteus\bin\release\win-x64` — the only path the game
   dev-loads. From a worktree, run `git submodule update --init --recursive`
   first, and check the copied `Proteus.dll` timestamp rather than trusting the
   build's output. **Do not overwrite that DLL just to run tests:** whenever the
   owner's game is running the test harness is on, so a copy reloads the plugin
   under whatever in-game QA another session is running. Run unit tests
   from your own worktree's build; copy only when your build is about to be
   used in game (your own in-game QA, or the finished build).

## Project Overview

Proteus is a Dalamud plugin for FFXIV (C# 14, .NET 10, x64, ImGui via Dalamud
bindings) that composites overlay textures onto a character's skin and gear at
runtime, draws "second skin" shells as gear, and edits the models of any
installed Penumbra mod (reshape, refit to another body, part toggles, hat
compatibility). It talks to Penumbra and Glamourer over IPC through its own call
gates (`Proteus/Interop/Ipc/`, checked against `docs/ipc-contract.md`; the API repos
are git submodules used only by the tests, never shipped), ships a native BCn compression shim, and a headless refit
CLI. Release assets are served through a Cloudflare worker (`dl.solona.info`).
User-facing docs: `README.md` (translated under `docs/`), `For Creators.md`.

**Before building features, read the product docs** in `docs/product-context/`
(vision, strategy, requirements). Architecture decision records are in `docs/adr/`.
This project's structured AI development workflow, if one is configured, is
documented by that workflow's own tooling (e.g. its installed plugin).

## Commands

- `dotnet build Proteus/Proteus.csproj -c Release` — build
- `dotnet build Proteus.Refit/Proteus.Refit.csproj -c Release` — build the headless refit CLI (the tests build it too, for its `--size-set` tests; still run it whenever `Proteus.Refit/` changes)
- `dotnet test Proteus.Tests/Proteus.Tests.csproj -c Release --filter "Suite!=Diagnostic" -- RunConfiguration.TreatNoTestsAsError=true` — the full suite: before a release tag only, under 10 min wall (unfiltered, as CI runs it, it also takes the diagnostics)
- `dotnet test Proteus.Tests/Proteus.Tests.csproj -c Release --filter "Speed!=Slow"` — the quick suite: before every push (also `npm test --prefix worker` when `worker/` changes)
- `dotnet test Proteus.Tests/Proteus.Tests.csproj -c Release --filter "Suite=Diagnostic" -- RunConfiguration.TreatNoTestsAsError=true` — the diagnostic tests: on demand only, never before a release (one class: add `&FullyQualifiedName~<Class>` inside the filter)
- run: bump `Plugin.BuildNumber`, build, copy `Proteus/bin/Release/win-x64/` to `E:\repos\Proteus\Proteus\bin\release\win-x64` — the game dev-loads it (no app URL; verification is in game)
- stop: none — unload the plugin in game via `/xlplugins`
- optional, contributors using Claude Code: after a passing review and QA of a non-trivial change, silences the PR recommendation: `sh .claude/hooks/pr-ready.sh "<ran|skipped|blocked>: <reason>"`
- single test: `dotnet test Proteus.Tests/Proteus.Tests.csproj -c Release --filter "FullyQualifiedName~BodyRetargetTests"`
- default branch: `test` — reviews diff against it; work merges into it (`main` is the stable release branch)
- in-game QA: the test harness (local builds only, ADR 0002), always on on the owner's machine (no need to ask for `/proteus harness on`); QA reads the port and token from `%APPDATA%\XIVLauncher\pluginConfigs\Proteus\test-harness.json` and drives it with curl — see `docs/agent-rules/adversarial-qa.md`. Check a build has it: `dotnet test Proteus.Tests/Proteus.Tests.csproj -c Release --filter "FullyQualifiedName~HarnessBuildFlagTests"`

## Architecture

```
Proteus/                 the Dalamud plugin
  Services/              compositor, second-skin/.mdl writers, body refit/retarget, hat compat, imports
  Interop/               Penumbra/Glamourer IPC bridges, live game-memory access
  Gui/                   ImGui windows: Mods, Studio, Import, Export, Settings
  Models/                sidecar metadata, colour tables, presets
  Localization/          Strings.cs + en.json and 7 translations
  native/                proteus_bcn.dll BCn compression shim (built WITHOUT /arch:AVX2)
Proteus.Refit/           headless refit CLI (bodies by file path; --size-set sizes a whole unpacked mod; --glb exports one pack as a .glb for solona.art; --variant-repoint applies Gear variants to a .pmp for solona.art)
Proteus.Tests/           xunit tests; user data only via LocalData + [LocalDataFact]
XivLiveMesh/             CPU skinning / picking for the live brush
worker/                  Cloudflare worker that edge-caches release assets
Glamourer/, Penumbra.Api/  git submodules: the IPC APIs, read by IpcContractTests only (not shipped)
```

## Testing

xunit + NSubstitute in `Proteus.Tests/`, one `*Tests.cs` per unit; synthetic
fixtures (`SyntheticModel`, `SyntheticPack`, …) and `Fixtures/`. Tests that need
real game or mod files read them via `LocalData` and are marked
`[LocalDataFact]` so they skip on CI — never hard-code a local path. While
iterating run only targeted `--filter` tests. Before every push run the quick
suite (`--filter "Speed!=Slow"`); the full suite runs only before a release
tag. A test that takes 5 s or more gets `[Trait("Speed", "Slow")]` (on the
class when all of it is slow; a class fixture's setup counts against its
class) — unless it is one of the Sensitive Areas writers' own tests or a
build-enforced rule test (`LocalizationTests`, `SupplyChainTests`), which stay
in the quick suite. Golden baselines (`GoldenTests`, `GoldenCrossBodyLocalTests`,
`SkinTuckGoldenTests`) run with the release. The full suite's budget is
10 minutes wall, build included. Diagnostic tests carry
`[Trait("Suite", "Diagnostic")]` and keep Slow (`SuiteBudgetTests` checks). A
full run over budget before a release: report the overrun to the owner and, in a
reviewed follow-up (never mid-release), move the tests whose slowest row took
15 s or more in that run (`--logger trx`) — but not a cheap test whose time is
shared setup moved onto it; a class fixture's setup counts against every test of
its class, and 7.5 s or more measured idle moves the whole class (tags on the
class) unless it holds exempt tests. Exempt (listed in `SuiteBudgetTests`): the
Sensitive Areas writers' own tests and tests that exercise a write/build/save/undo
of those writers directly (not as setup), write-behaviour tests in a fixture
class, the build-enforced rule tests, the golden baselines, and a failing test
until it is fixed. The worker has its own `npm test` in `worker/`.

## Sensitive Areas — the security surface

The canonical list of files/areas where mistakes are expensive. Treat any
change touching these with extra scrutiny — a more careful review, a
stronger reviewer model if one is available, an explicit call-out in the PR
description. Keep the list short and concrete; if the rationale for an entry
needs more than a line, link a page under `docs/` for the depth rather than
expanding here.

- Binary game-file writers (`Services/SecondSkinWriter.*`, `Model*Writer.cs`, `ModelLodTrimmer.cs`, `GearMaterialWriter.cs`) — a malformed .mdl/.mtrl/.tex crashes the game; `ModelSkinSeamWriter.cs` adds vertices to a refit's kept skin where its converted uvs cross a seam (read back before it is used, else the skin is only relit)
- Writes into users' Penumbra mods (`ModPath.cs` — the one containment check: a path from a mod's own records or redirects, which a third-party mod controls, never leads a write or delete outside the mod; `RefitModService.cs`, `MeshToggleService*.cs` (incl. its cleanup of switches deleted in Penumbra, which clears only names Proteus introduced and writes defaults only through `PenumbraModMeta.SetImcDefaultMask`; never writes or deletes a same-named group that edits another item), `PenumbraModMeta.cs`, `ModelBackupOrder.cs`, `MeshVolumeService.Retire.cs` (a size made again over a brushed model retires the brush's entry and moves its backup out of the mod, into the plugin config folder; refused when another feature backed the file up too), `HairPort/HairPortWriter.cs` — adds redirects inside the author's own options, including own-named material redirects (`…_portNNNN.mtrl`) at paths the game does not ship: refused rather than saved without, kept while any port relies on them (the default data's included); a port "with ears" adds the game's own ears (`HairPort/HairEars.cs`, `ModelMeshAppendWriter.cs`) on `…_earsNNNN` materials and textures its own option always publishes, taken out only while they name a file under `Hair Ports/`; a race ported both ways gets one on/off option group per mod (`HairPort/HairEarsSwitch.cs`: found by its entries, never by name; appended, never deleted — Penumbra fails to reload a mod with saved settings that lost a group — but left without effect; a same-named or retyped group is left alone); Undo also takes old ports holding a game-named redirect in the undone race's material folder; `HairPort/EarlessHairWriter.cs` + `PenumbraModMeta.SwapOptionRedirects` — repoint them at earless copies; `ShaderUpgrade/ShaderUpgradeWriter.cs` — rewrites worn legacy gear .mtrl in place, adds derived .tex masks and their redirects; never undone or rewritten while a row matcap depends on it (`MatcapRowCut.Dependencies`); `VariantRepoint/VariantRepointWriter.cs` + `PenumbraModMeta.EditContainers` — copy worn mods' material redirects to other variant folders inside the author's own options and combining containers) — edits persist and travel with exports; groups append, never insert; never author v3
- Matcaps (`Matcap/MatcapWriter.cs` + `Matcap/MatcapRowCut.cs` + `Matcap/MatcapGlassCut.cs` + `ModelMaterialWriter.cs`) — split ticked parts into new meshes on a new `characterreflection` material; publish the material, mask and baked texture as **default-data** redirects under `…_mcap<token><N>` names; backups in `matcap-backup` (retired to `-superseded`); a library mod's **collection setting** is written only after the user confirms switching it on. A matcap **on one colour row** also moves the row's triangles onto `…_mcut<token><N>` cut copies of the part's own material, redirected per variant folder the way the author's material resolves — **inside each author option or Combining container that redirects it**, in default data for a game-served folder, in the worn folder's containers otherwise — never at the author's own path; removed by file on Undo (Gear variants' copies included), unclaimed cut redirects swept (redirects only, never files); a **glass** part's cut copy is moved to character.shpk by grafting a game character.shpk material's parameters onto it (`Matcap/MatcapGlassCut.cs`, structurally gated — the author's glass file is never written)
- Overlay row matcaps (`SecondSkinService.ShellMatcap.cs`, `Matcap/ShellMatcapLedger.cs`, `SecondSkinWriter.MatcapFootprint.cs`) — a companion layer on a new `characterreflection` material beneath a Cloth shell, written only into Proteus's own output mod, and the main shell's normal blue cut to 0 on the row (a wrong cut opens holes in the shell); `Matcap/ShellMatcapFiles.cs` + `Gui/ShellMatcapPicker.cs` copy a picked image into the overlay mod's own `Proteus/Matcaps` (a bare name only, never a path from the sidecar; never overwrites)
- Gear variants (`VariantRepoint/VariantRepointWriter.cs`) records only the copies it actually added: a key a container already holds is neither written nor recorded, so its Undo never takes out someone else's redirect; `Proteus.Refit/VariantRepointCommand.cs` runs that writer (and `VariantRepointWriter.AddDeclines`) on a temp extraction of a .pmp and writes a new pack (never the input); `Proteus.Refit/PackArchive.cs` is the pack reader's guard for it and `--glb`; `PenumbraModMeta.AmbiguousContainers` names the containers a write by name can't single out, which it leaves alone
- Old Bibo skin (`Services/OldBiboSkin/OldBiboSkinWriter.cs` + `OldBiboSkinStage.cs`, on the Gear variants walk) — renames a worn women's `_b` skin material to `_bibo` in a third-party mod's .mdl in place, only when its skin fits the Bibo uv layout and the `_bibo` is served wherever the garment is on; structurally validated before the write (a malformed .mdl crashes the game), backed up in `biboskin-backup` with the backup-order stamps; record rels checked by `ModPath`
- Necklaces and bracelets (`Services/ShowAccessories/ShowAccessoriesWriter.cs` + `ShowAccessoriesStage.cs` + `PenumbraModMeta.EditEqp`, on the Gear variants walk) — on by default: writes the worn chest piece's EQP Body entry in a third-party mod's own manifest (default data and every container), only where the game's table and all the mod's entries hide the accessory; one all-or-nothing write under the manifest lock, recorded in `Proteus/showaccessories.json`; an entry someone changed since is never rewritten or undone until they press Show (an author's update, where the mod's files change with it, is judged afresh); the automatic path never redraws the character
- Accessories saved from ticked parts (`Services/PartsAccessory/`, `ModelSubsetWriter.cs`, the `RefitModService` registration queue) — a NEW mod in the mods root, never the source (read only inside it, by `IsUnder`); textures the source ships copied to owned `…_pacc<token>.tex` paths, never redirected at a path the source or game serves; staged with the manifest written last, moved into place, the marker removed after; the per-save sweep deletes only marker folders in the two staging places (an in-root one holding a manifest is left), never through a link
- Wearing a Studio pick (`Services/StudioWear/`) — only the player's click in the model list, and only while `StudioWearPicks` is on, writes the collection: the picked option, a refit group of ours back to Original, the mod on when it was off, never a priority; a mod another plugin holds or an option it can't name for certain is left and said; auto refit leaves that mod alone (`AutoRefitWatcher.LeaveAsChosen`)
- Hair flow (`Services/HairFlow/`, `MeshVolumeService.Shine.cs`) — the brush writes strand directions into the hair's own .mdl (a second tangent element, added where there is room; a malformed write crashes the game); **Shine** rewrites the hair's mask `.tex` in place in every option that serves it (header, offsets and length kept), under the brush's record and backup, always from the author's file: `JudgeShine` is the only place that says whose bytes a mask holds, and a mask updated since is never written over (its old backup goes to `meshvolume-backup-superseded`)
- Featureless bulge (`Services/Bulge/`, `BodyRetarget.Bulge.cs`) — `BulgeSwap` rewrites a TBSE body's genital piece in place (vertex streams and index buffer; a malformed write crashes the game), and the bulge it draws travels into every refit saved into users' and authors' mods; its embedded assets are carved out of the licence (THIRD_PARTY_NOTICES); `BulgeSwap` also fits the bulge onto a hole read off the body's skin (an equal count point for point, another count re-stitched); `GenitalSwitches` copies the new body's genitals (and the piercings on them) into the garment once per switch set of the garment's own penis pieces (extra submeshes through the writer's `ContentGeometry.Switches`)
- `Proteus/Interop/` — unsafe struct offsets and IPC threading (Penumbra events fire on the caller's thread), and the character freeze (`CharacterFreeze`: writes the player's own action-timeline slot speeds; re-zeroes only learned idle timelines; restores every held slot still at 0), and Copy Logs' picture (`ScreenshotGame`, driven by `Services/GameScreenshot.cs`: hides the game's HUD for a few frames, takes no picture unless the HUD reads hidden throughout, and always puts back only what it hid)
- `Proteus/Configuration.cs` migrations — a mistake loses user settings
- `LogAnonymizer.cs` / `LogExportService.cs` / `SettingsReport.cs` — the exported zip is posted publicly: no Windows user, character or collection name in either text; the settings never print a design's or a user-made preset's name, a preset's description, a mod author's name or a folder path of the user's, and print bindings and presets field by field; of other plugins' log lines only Penumbra's warnings and errors and Dalamud's loader's are kept, as the rest can name other players; Proteus's own log lines name designs and presets by id
- `Proteus/TestHarness/`, the `ProteusTestHarness` switch in `Directory.Build.props` and the release workflows' harness guard — a local control port that writes into mods and, for the session, the character's gear and mod settings, the character's emote and camera, Glamourer design applies, live design-binding state and the mods' own settings a harness-triggered restore changes (put back from memory; Before values in `backups/<session>/binding.json`), session gear bindings and the gear-binding toggle (put back from memory; gear-binding permanent writes made while the harness has any change recorded go into `binding.json`; the gear engine is rolled back to its pre-session state at put-back, unless a bound design took over during the session, which ends those records: a mod such a piece changed then keeps that piece's value even after it comes off, and its earlier value is not recovered; pre-session pieces no longer worn are released (mods put back, handed over or switched off) once every gear-written setting is back), and the auto refit preference the worn-refit trigger and the one-mod worn-refit undo change (put back only while still as their job left it; Before in `backups/<session>/autorefit-preference.json`); runs auto refit's Undo for one worn mod (backed up first, never deleting a mod), and asks Penumbra's own installer, through a harness-only gate (ipc-contract §6 H3), to install a local .pmp (`/actions/install-mod`, kept); must stay compiled out of every CI build (ADR 0002)
- `.claude/settings.json` and `.claude/hooks/` — loaded by every agent session in the repo, the owner's too; a broken hook adds latency or errors to every matched call (its command ends in `|| true`, so it never blocks), and a contributor PR changing them takes effect as soon as its branch is checked out, so review it before it is checked out
- `worker/`, `.github/workflows/` and `.github/dependabot.yml` — live release distribution; actions stay SHA-pinned (`SupplyChainTests`)

## Review & Planning Guidance

- Code review guidance: `docs/agent-rules/code-critic.md`
- Planning guidance: `docs/agent-rules/plan-critic.md`
- Adversarial QA in game (the test harness): `docs/agent-rules/adversarial-qa.md`
- Contributing from a fork with Claude Code (the advisory PR reminder hook): `docs/agent-rules/contributing-with-claude.md`
