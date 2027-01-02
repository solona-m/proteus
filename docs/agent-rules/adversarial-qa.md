# Adversarial QA in game: the test harness

Proteus runs inside FFXIV, so QA reaches it through the **QA test harness**: a small
HTTP API inside the plugin, driven with `curl`. It exists only in local builds (CI
compiles it out; see `docs/adr/0002-qa-harness-compile-out-and-threat-model.md`),
listens on IPv4 loopback only, and needs a per-session token.

## Before you start

1. The user must have the game running, be logged in, and have the build
   dev-loaded from `E:\repos\Proteus\Proteus\bin\release\win-x64` (AGENTS.md Rule 5).
   You cannot launch the game or log in.
2. The build must contain the harness. The build prints
   `Proteus test harness: compiled IN`; the check command is
   `dotnet test Proteus.Tests/Proteus.Tests.csproj -c Release --filter "FullyQualifiedName~HarnessBuildFlagTests"`.
   `compiled OUT` locally means the shell has `CI=true` (or `GITHUB_ACTIONS=true`)
   set — a Blocker; report it.
3. The harness is **always on** on the owner's machine (`/proteus harness on`
   stays on across plugin reloads), so don't ask for it — read the session file.
   Only the user can turn it on (a `harness` line in the dev-command file is
   refused), so if it is off there, that is a Blocker to report. On any other
   machine (a contributor's), ask the user to type `/proteus harness on`.
   Another session may be running in-game QA at the same time: never overwrite the
   dev-loaded DLL except to load the build you are about to test (AGENTS.md Rule 5).
4. **Not listening is a Blocker**, never a reason to work around it: no session
   file, a refused connection, or `/health` failing → stop and report.

## Finding the port and token

The session file is
`$APPDATA/XIVLauncher/pluginConfigs/Proteus/test-harness.json`
(`XIVLauncherCN` on the Chinese client):

```json
{"port":51234,"token":"…","pid":1234,"build":1411,"buildStamp":"11-01 14:59:12","session":"a1b2c3d4e5f6","startedUtc":"…"}
```

Every request: `http://127.0.0.1:<port>` (use `127.0.0.1`, not `localhost` — the
listener is IPv4 only) with `Authorization: Bearer <token>`. Never put the token in
a URL. After a plugin reload the port, token and session all change: **re-read the
file after a 401 or a refused connection.** A new `session` also means the log
cursor started again from 1.

```bash
F="$APPDATA/XIVLauncher/pluginConfigs/Proteus/test-harness.json"
PORT=$(python -c "import json;print(json.load(open(r'$F'))['port'])")
TOKEN=$(python -c "import json;print(json.load(open(r'$F'))['token'])")
H="Authorization: Bearer $TOKEN"
curl -s -H "$H" http://127.0.0.1:$PORT/health
```

Browsers are refused (any `Origin` header gets 403); so is a `Host` other than
`127.0.0.1:<port>` or `localhost:<port>`.

## Endpoints

Errors are always `{"error":{"code","message"}}`. A `503 framework-timeout` means the
game's framework did not run the request within 10 s (a loading screen): wait and
retry — abandoned work never runs later. A `503 too-many-connections` means more than
four requests were open at once: retry when one finishes; it is never a busy run
(`409 busy`). A body that repeats a field is refused: `400 bad-json`; a query string that repeats a key, on any route: `400 bad-request`.

| Route | What it does |
|---|---|
| `GET /health` | `{ok, harness, session, build, buildStamp, penumbra, loggedIn, pluginEnabled}` |
| `GET /state` | The live character (race, tribe, gender, body type, drawn race code), the player collection's id, `collectionProbe` (ids only: Penumbra's object lookup `objectValid`/`individualSet`/`effectiveId` next to the collection it drew the player with, `drawnId`/`drawnOutcome`, and the CN-client fallback the plugin published, `fallbackId`; on a Latin-named character expect `drawnOutcome:"ok"`, `drawnId == effectiveId == collection.id` and `fallbackId:null`, and no `[Proteus] player collection` line in `/log`), every drawn model (`slot`, `loaded`, `gamePath`, `resolved`, `modDir`; `slot:-1` = Penumbra resolves it but it is not drawn), `materials` (every gear material game path Penumbra resolves for the player and its `resolved` file — a row matcap's `…_mcut…` cut path should resolve to its `Proteus Matcaps` file while the author's path still resolves to the author's), the compositor (`phase`: `boot-hold`/`compositing`/`pending`/`idle`, last result, last refresh), `redraws` (`count`, `lastAtUtc`), `autoRefit` (`busy`, `pending`), `shaderUpgrade`, `variantRepoint`, `oldBiboSkin` and `showAccessories` (below), the current `job`, `gear` (the ten slots in order: `slot`, `item`, `dyes`, and `set`/`variant` only for a Glamourer custom id; nulls when Glamourer cannot be read) and `shellMatcaps` (each overlay row matcap in the last composite: `mod`, `group`, `option`, `row`, `sub`, `image`, `status` — `drawn`, `no-room`, `image-missing`, `image-name-invalid`, `image-unreadable`, `image-not-square`, `image-too-large`, `no-template`, `row-empty`, `nothing-drawable`, `uv-unsafe`, `not-cloth`, `print-row`, `failed` — and `rowTexels`, `cutTexels`, `triangles`) and `harnessChanges` (`stopping`, and this session's recorded equips `gear[]` with `original`, `applied`, `requested`, `verified`, and holds `holds[]` with `before`; `autoRefitOverride` and `autoRefitPubesOverride` are the session's auto-refit overrides, null when unset). No names. |
| `GET /log?since=<n>&max=<m>` | Plugin log lines after cursor `n` (`max` default 200, cap 2000): `{session, next, oldest, dropped, lines:[{seq,text}]}`. Pass `next` back as `since`. `dropped:true` = lines were lost to the ring. |
| `GET /screenshot?ui=true\|false` | The game screen as PNG (`ui=false` = before Dalamud's UI). 429 while another is taken; 503 `capture-timeout` when the game is minimised or not rendering. |
| `POST /actions/refit` | `{"mod":"<Penumbra folder name>","bodies":["rue","tbse@women"],"remake":false}` → 202 `{job, modDir, state}`. A body may also be `mod:women:<folder>` / `mod:men:<folder>` (an installed body mod without a size list of its own, any case; no suffix allowed on it). `<women's key>@men` ("rue@men") makes women's sizes of the men's shoes and gloves women wear too; on a men's or `mod:` key → 400 `invalid-field`. `skippedBodies[].reason` is `not-installed` (no installed mod for the key, though the pieces' race fits) or `not-offered` (the pieces' race or parts don't fit, or the key names the mod being refit itself). Runs the Studio's "Make every size" with the Studio's current settings, after backing the mod up; then reloads the mod and redraws. Optional `"keepHiddenSkin":true\|false` overrides the Studio's "Keep hidden skin" for that run alone (never saved; anything but a bool → 400 `invalid-field`); the result's `options.keepHiddenSkin` is the choice used, and a ticked run logs "size set: hidden skin kept whole". Optional `"pubes":true\|false` overrides the size set's "Keep the new bodies' pubes" the same way (never saved; anything but a bool → 400 `invalid-field`); the result's `options.pubes` is the choice used. Optional `"ends":true\|false` overrides "Include shoes and gloves", `"madeOn":"<body mod folder>"` and `"madeOnSize":"M"` (needs `madeOn`, else 400) are the Studio's "Made on" choices — all for that run alone and reported in `options`; a job fails before its backup with `made-on-not-a-body` or `made-on-size-unknown` (which names the sizes). Each size's log line names its skin triangles added and cut. |
| `POST /actions/restore` | `{"job":"<refit job id>"}`, or `{"mod":"<folder>"}`, or `{"mod":"<folder>","backup":"<backupId>"}` → 202. |
| `POST /actions/shader-upgrade` | `{"enabled":true\|false}` and/or `{"maskGloss":"inverse-specular"\|"low"\|"mid"}` → 200 `{enabled, maskGloss}`; `{"undoWorn":true}` (optionally `"decline":false`) or `{"upgradeWornNow":true}` → 202 `{started}`. Switches the gear shader upgrade as its Settings checkbox does; `maskGloss` picks how the diffuse form's derived mask fills its roughness channel, for this session only (never saved) and only for files written after it; `undoWorn` / `upgradeWornNow` run the two Settings buttons. 409 `busy` while a run or auto refit is working; 400 `invalid-field` for an unknown field or value, a wrong type, no field, `decline` without `undoWorn`, or both runs at once. |
| `POST /actions/variant-repoint` | `{"enabled":true\|false}` → 200 `{enabled}`; `{"undoWorn":true}` (optionally `"decline":false`) or `{"repointWornNow":true}` → 202 `{started}`. Switches "Gear variants" as its Settings checkbox does; `undoWorn` / `repointWornNow` run the two Settings buttons. 409 `busy` while a run, the shader upgrade or auto refit is working; 400 `invalid-field` for an unknown field, a wrong type, no field, `decline` without `undoWorn`, or both runs at once. |
| `POST /actions/old-bibo-skin` | `{"enabled":true\|false}` → 200 `{enabled}`; `{"undoWorn":true}` (optionally `"decline":false`) or `{"fixWornNow":true}` → 202 `{started}`. Switches "Old Bibo skin" as its Settings checkbox does; `undoWorn` / `fixWornNow` run its two Settings buttons. It shares the Gear variants walk: 409 `busy` while that walk (either stage), the shader upgrade or auto refit is working; 400 `invalid-field` for an unknown field, a wrong type, no field, `decline` without `undoWorn`, or both runs at once. `/state.oldBiboSkin`: `enabled`, `busy`, `waiting`, `awaitingRedraw`, `renamed[]` (`modDir`, `file`, `gamePaths`, `names[]` with `from`, `to` and `served` — the `_bibo` that serves it: `gamePath`, `modDir`, `file` inside that mod — and `vote`: `matched`, `bibo`, `gen3`, `vertices`, `size`, `medianNearM`), `left[]` (`modDir`, `file`, `reason`, `vote`) and `lastRun`. **It WRITES INTO THE WORN MODS**: to leave nothing behind, switch it off first (`{"enabled":false}` — with it on, the walk after the undo's redraw renames the file again), then undo with `{"undoWorn":true,"decline":false}` and put the switch back as you found it. |
| `POST /actions/show-accessories` | `{"enabled":true\|false}` → 200 `{enabled}`; `{"undoWorn":true}` (optionally `"decline":false`) or `{"showWornNow":true}` → 202 `{started}`. Switches "Necklaces and bracelets" as its Settings checkbox does; `undoWorn` / `showWornNow` run its two Settings buttons. It shares the Gear variants walk: 409 `busy` while that walk (any stage), the shader upgrade or auto refit is working; 400 `invalid-field` for an unknown field, a wrong type, no field, `decline` without `undoWorn`, or both runs at once. **It WRITES INTO THE WORN CHEST PIECE'S MOD, and both runs can redraw the character** (see the section below). |
| `GET /hair-port?mod=<folder>&hair=<hair model game path>` | Read-only: what the Studio's "Port to all races" lists for that hairstyle — `{modDir, hair, source, sourceRace, id, otherSexNote, rows:[{race:"c0101", ears, label, state: open\|covered\|ported\|stale\|no-style\|other-sex-authored\|ported-elsewhere\|ported-other-ears\|no-ears, otherSex, ownVersion, ownSkeleton, tickable, defaultTicked, declined, stateText, warning, portedFrom}], ports:[{race, targetGamePath, sourceGamePath, group, option, file, auto, est, skeletonFrom, portVersion, ears}]}`. A Miqo'te race has two rows when the hairstyle has no ears of its own: `ears:false`, and `ears:true` ("with ears": the game's own ears added). `ported-other-ears`: the race is ported the other way, and porting this row adds it, with an on/off option group for the ears (tickable, never default-ticked); both rows read `ported` once the mod has both. `earsSwitch`: `{group, races}`, that option group's name in the mod and the races it switches, null without one; `no-ears`: the game's hairstyle has none. `hair` may use either slash and any case; a port of ours stands for the author's hairstyle it was made from (`source`). `warning` is set only on `ported`/`stale` rows. `ported-elsewhere`: another hairstyle of the mod has a port of that race in a place this one is published from — tickable, never default-ticked; `portedFrom` is that hairstyle's game path (null otherwise). 404 `hair-not-in-mod`, 409 `legacy-mod`, 409 `mod-unreadable`. |
| `POST /actions/hair-port` | `{"mod":"<folder>","hair":"<hair model game path>","races":["c0101","c0401"]}` → 202 `{job, modDir, state}`: the Studio's **Port** button for those races (leave `races` out for the Studio's default ticks), after a backup; then reloads the mod and redraws. Add `"ears":["c0801"]` (Miqo'te races also in `races`) to port those on their "with ears" row, or `"both":["c0801"]` (likewise, and not also in `ears`) for both rows; without either they are ported plain. Porting only adds: a race that has the other row ends with both. `{"mod","hair","remove":true}` is the **Remove ports** button. Only races the Studio lets you tick are ported; the rest come back in `result.skippedRaces` (`not-listed`, `covered`, `ported`, `no-style`, `other-sex-authored`, `own-version`, `own-skeleton`, `no-ears`). `ported`, `skippedRaces` and `refused` entries carry `ears`. Job kinds `hair-port` / `hair-remove`; `result` = `{action, summary: ported\|switched\|nothing-to-port\|nothing-ported\|removed\|nothing-to-remove, resultLine, source, asked, skippedRaces, ported:[{race, group, option, est, skeletonFrom}], stripped, refused:[{race, reason}], warnings, current, saved, replaced:[{race, from}]}` — `switched`: only the ears' option group was written; `switch` is `{group, added, written, error, mayBeOff}` or null — `replaced` lists races whose port replaced another hairstyle's (`from`, its game path); a `ported-elsewhere` race is ported only when listed in `races` (remove: `removed, message, remaining`). No backup is taken when nothing would be written. 400 `invalid-field` for a bad `hair`, `races` that are not playable `cNNNN` codes, `remove` other than `true`, or both; 409 `hair-port-busy` (below). |
| `POST /actions/equip` | `{"slot":"Body","item":12345}` or `{"slot":"Body","set":317,"variant":2}`, optionally `"dyes":[stain1,stain2]` (Glamourer stain ids 0–255; default none; put-back restores the original's) → 200 `{slot, sent, item, set, variant, dyes, previous, original}` (`readBack:false` when the worn item could not be read back). Equips through Glamourer for this session only (no lock, no design). Slots: Head, Body, Hands, Legs, Feet, Ears, Neck, Wrists, RFinger, LFinger (any case). `set`/`variant` equip that model even when no item uses it. **Empty a slot**: `{"slot":"Ears","nothing":true}` equips Glamourer's Nothing for the session (`nothing` must be `true` and alone: with `item`/`set`/`variant`/`dyes`, or not `true` → 400 `invalid-field`); the answer has `nothing:true`, `sent:0`, `item` = the Nothing id read back (every equip answer carries `nothing`), and `/state.harnessChanges.gear[]` shows `nothing`. Put-back restores the original even after Proteus has put its invisible carrier into the emptied slot (or writes nothing when the original was empty); a piece the player put on since is `changed`. While a slot is emptied, `put-back` answers 409 `busy` until `/state` shows the compositor `phase: idle` and no carrier retry is pending: wait and retry. **Testing a carrier slot**: empty it with `nothing`, wait for the composite, check `/state.models` lists `a0053…_ear` (or the slot's carrier), check `/state.harnessChanges` and the log (`equipped item #… in "ear"`, `InjectedRingSlot`); do **not** equip into the slot while the carrier is on (known issue #115: the equip is not refused and replaces the carrier), wait for `phase: idle`, then put back. **Take Proteus's carrier off in place**: `{"slot":"Ears","carrierOff":true}` (`carrierOff` must be `true` and alone, else 400 `invalid-field`) sends Glamourer's Nothing into a slot holding the carrier Proteus **recorded** there (409 `no-carrier` otherwise: no record for the slot, or the recorded item is not what Glamourer says is worn; judged on that read alone, so a carrier equipped since the last walk is accepted) → 200 `{slot, carrierOff:true, sent:0, item, previous}`. It records nothing (put-back writes nothing there) and leaves Proteus's record standing: Proteus must put its carrier back by itself. **Recipe (a stale "drawn" verdict)**: with the carrier on and `/log` showing "second skin is drawn", read `/state.redraws.count`, send `carrierOff`, read it again — **if the count changed, the repro is invalid** (a redraw already stales the verdict): report a Blocker, not a pass. Then within ~7 s `/state.models` must list `a0053…_ear` again (judge on that, not on the log line) and `/log` shows the Debug "not trusting the confirmation" line naming its evidence and "carrier was off — asked". A second `carrierOff` ~6 s after the re-equip gives exactly one more re-equip (two in all, no extra asks). 400 `invalid-field` / `item-invalid`; 409 `busy`, `auto-refit-busy`, `not-logged-in`, `carrier-slot`, `no-carrier`, `glamourer-refused`; 503 `glamourer-unavailable`, `harness-stopping`. |
| `POST /actions/mod-settings` | `{"mod":"<folder>","enabled":false}`, `"priority":1000` and/or `"options":{"<group>":["<option>"]}` (any combination, at least one) → 200 `{mod, collection, enabled, priority, options:[{group,options}], before, redrawRequested}`. Holds the mod in the player's collection with a Penumbra **temporary** setting, never saved: `options` selects options for the hold (each named group's selection replaced; every other group kept as it is; a Single group takes exactly one option, a Multi/Imc/Combining group any number), else its options are kept. Names resolve as `/bindings` resolves them (exact, else one case-insensitive match, in the mod's spelling); the answer echoes the whole selection sent, names scrubbed (assert on the status and `/state.models`, not the echo). Put-back removes the whole hold: the collection's own options show again. `options` alone leaves an unconfigured mod off: send `"enabled":true` too. Never with `"permanent"`. 400 `invalid-field` (bad `options` shape, a Single group without exactly one option, an option or group named twice, a case-ambiguous name, `options` with `permanent`); 404 `option-not-found` (an unknown group lists the mod's groups, an unknown option its group's options); 409 `mod-unreadable` (its `meta.json` or a group file cannot be read); 409 `held-elsewhere` when another plugin (Glamourer, design binding) holds it; 404 `mod-not-found`; 400 `managed-mod`; 409 `no-collection`, `penumbra-refused` (Penumbra's code, e.g. `OptionMissing`); 503 `penumbra-unavailable`, `harness-stopping`. `/state.harnessChanges.holds[].options`: the groups the harness selected (`[{group,options}]`, null when none). |
| `POST /actions/mod-settings` with `"permanent":true` | `{"mod":"<Proteus mod folder>","enabled":false,"permanent":true}` → 200 `{mod, collection, permanent:true, enabled, priority, before:{enabled,priority}, redrawRequested}`. Writes a **Proteus** mod's own enabled/priority (not a hold), recorded for put-back (see **Design bindings**). 409 `not-a-proteus-mod`, `penumbra-refused`; 503 `record-failed`. |
| `POST /actions/put-back` | `{}` → 200 `{gear:[{slot,result}], holds:[{mod,result}], sweep, redrawRequested, studio:[{mod,files,panel,code,kept}], binding}`. Undoes every equip and hold of this session, then ends the Studio session (see *The Studio*), then the binding session (`binding` is null when there is none: see **Design bindings**). `output` is `{locks:[{file,result: released\|gone}], moveFault:{result: disarmed\|none}, fault:{result: cleared\|none}, autoRedraw:{result: cleared\|none}}` for the shell output routes (a cleared shell fault recomposites). 409 `busy` while a design apply or a pose change is still settling, and while a slot emptied with `nothing` is recorded and the compositor is not `phase: idle` (or a carrier retry is pending): wait and retry. Restoring a piece over Proteus's carrier also drops Proteus's record of that carrier. `gearBinding` is always present: `{override, sessionBindings, forgotten, kept, rolledBack, quiesced, release}` (see **Gear bindings**). |
| `GET /bindings?mod=<folder>&group=<g>&option=<o>&design=<guid>&names=1` | Read-only design-binding state: `{enabled, followsAutomation, restoresCharacterMods, unequipUnset, echoWindowOpen, echoMsLeft, active:{id, fields}, storeSha256, bindings:[{id, capturedUtc, mods, sha256}], designs:[{id, bound}], mod, design}`. With `mod` (and `group`+`option`): `{mod, governed, presetDriven, live:[{row,diffuse,emissive}], stored:[…], settings:{enabled,priority,options,temporary}}`; with `design`: its applied `fields`. Names appear only with `names=1`, scrubbed. `group`/`option` are looked up in the mod's own groups: an exact name wins, else a single case-insensitive match is used and echoed in the mod's spelling (`mod.group`, `mod.option`). Only these five query keys are taken. 400 `invalid-field` (an unknown query key; a name matching several groups/options when case is ignored); 404 `mod-not-found`, `design-not-found`, `option-not-found` (no such group or option, a simple mod included); 409 `mod-unreadable` (its groups can't be read); 503 `glamourer-unavailable`. |
| `POST /actions/glamourer-apply` | `{"design":"<guid>"}` (optionally `"allowAutoWriters":true`) → 200 `{design, activeBefore, activeAfter, finalizedSeen, settled, echoWindowOpen, echoMsLeft}`. Applies a Glamourer design to the character through Glamourer's own `ApplyDesign` IPC, as a user or plugin does (Proteus sees `finalized=DesignApplied`), and answers once its deferred work has settled. 409 `busy`, `auto-refit-busy`, `shader-upgrade-busy`, `variant-repoint-busy`, `hair-port-busy`, `not-logged-in`, `presets-pinned`, `put-back-first`, `auto-writers-on`, `model-change`, `glamourer-refused`; 404 `design-not-found`; 503 `glamourer-unavailable`, `record-failed`, `harness-stopping`. |
| `POST /actions/binding-edit` | `{"mod","group","option","row":<n>,"diffuse":"#RRGGBB"}` sets one live colour row (sub-row A) of a mod the active binding captured, through the colour editor's path; `{"mod","group","option","clear":true}` clears that option's live override, through **Reset to defaults**' (live-only) path. Leave `group`/`option` out for a simple mod's top level. → 200 `{mod, group, option, governed, live}`. Never writes the binding store or the mod's files. `group`/`option` resolve as on `GET /bindings` (wrong case edits the mod's own option). 409 `binding-off`, `no-active-binding`, `not-bound`, `preset-driven`, `gear-binding-driven` (a worn piece's gear binding drives the mod), `no-override-rows`, `busy`, `mod-unreadable`; 404 `row-not-found`, `mod-not-found`, `option-not-found`. |
| `GET /bindings/gear?names=1` | Read-only gear-binding state: `{enabled, effectiveEnabled, sessionOverride, storeSha256, mode (first-baseline\|running\|awaiting-departure\|held), pending, releasePending, releaseOwed, snapshot, snapshotLedger, worn:[{slot,item,name}], bindings:[{slot,item,name,session,mods,modCount,switchOffOthers,capturedUtc,sha256,worn}], active:[{slot,item,seq,overridesOnly,sessionCreated,claims:[{mod,kind}]}], ledger:[{mod,owner:{slot,item},kind,turnsOff,writtenGroups,original,written}], quiescedKeys:[{slot,item}], lastDecision:{atUtc,outcome,slots,winners,losers,steps:[{mod,slot,step}],skipped,released:[{slot,item,from,result}],automationHoldCapped}}`. `original`/`written` are `{enabled,priority,inherits,options}`. `worn` is empty while gear bindings are off. Item and mod names appear only with `names=1`, scrubbed. `turnsOff` marks a record whose earlier state is unknown (the piece was already worn when it was bound, at load, or when gear bindings came on): it ends in a switch-off. `snapshotLedger` counts the ledger entries the harness snapshot holds (0 with no snapshot). Only `names` is taken. 400 `invalid-field`; 503 `glamourer-unavailable`. |
| `POST /actions/gear-binding` | Exactly one of: `{"enabled":true\|false}` (the session toggle: overrides the saved setting until put-back) → 200 `{enabled, before}`; `{"bind":{"slot":"Legs","mods":["<Proteus mod folder>"],"switchOffOthers":false}}` (a **session-only** binding of the slot's worn item, capturing each mod's current setting and colours; never saved) → 200 `{slot, item, mods, replaced}`; `{"unbind":"Legs"}` (the slot's session binding: the worn item's, else the slot's only one) → 200 `{slot, item}`. Recorded first (`binding.json`), put back from memory. While gear bindings are off a bind changes only the store. 400 `invalid-field`; 404 `slot-empty` (nothing, or a Glamourer Nothing id, is worn there), `mod-not-found`; 409 `stored-binding` (that item has a saved binding: never replaced), `not-session` (no session binding there, or it is saved), `carrier-slot`, `not-logged-in`, `busy` (a gear-binding settle is due, a design apply is settling, or a job runs); 503 `glamourer-unavailable`, `penumbra-unavailable`, `record-failed`, `harness-stopping`. |
| `GET /studio` | The Studio's state: `open {modDir,file,gamePath}`, `freeze` (the character freeze — see **Freeze character**), `window`, `tool`, `mode` (parts/polygons/all), `view`, `settings {mirror,adjacent,falloffMm,moveSkin}`, `effective {mirrorNow,adjacentNow,falloffMm,skinMovesNow,followReady}` (`effective.falloffMm` is 0 when the falloff does not apply: All mode, or adjacent off), `parts [{label,material,island,skin,locked,moves}]`, `chosen`, `all {seeds,movingRows,rows,includesSkin,pivot}`, `pivot`, `help`, `edit {dirty,canUndo,worstMm,saveOwed,editVersion}`, `status`, `matcapPreview {state: none|building|shown|note, note, drawnNote, gamePaths}` (the Matcaps click preview), `flow {ready, error, hairMeshes, otherMeshes, withoutElement, set, shine {percent, files, busy, note}}` (the Hair flow tool, read while it is the tool: `set` counts the combed points; `shine.percent` is null until read or when not known, `note` says why the slider is off), `harnessOpened`, `session`. Positions are model space, metres. Each part also has `authorSwitched` (its model file tags it with a switch letter). `switches` is the open mod's part-switch record: `{items:[{group, setId, slot, adopted, switches:[{name, letter, liveBy}], retired, unhealed, files}], pending, afterBrush, harnessHeld}`; `liveBy` lists why the mod still drives the letter now (`imc`, `varies`, `clear-beside-unknown`), `[]` when the next cleanup takes it out, null when the manifest can't be read or the item's set and slot are unknown (an old record). |
| `GET /studio/pick-probe` | Read-only. **Aim:** one of `?x=<px>&y=<px>` (viewport pixels, top-left origin, as `/screenshot` and the mouse) or `?model=<file, game path or one unique substring>[&attribute=<name>][&index=<n>]` (that worn model's `index`-th triangle, middle by default, among those whose submesh names `attribute`, from its unfiltered read; cast as the mouse ray at that triangle's screen point, `ray.kind: screen`, or a camera ray if it is off screen, `camera-fallback`). **Answer:** 200 `{elapsedMs, ray{kind,origin,direction,screen}, aim{file,attribute,triangle,read,hiddenInGame,world,distance}, armed{brush,pick,painting,gizmoCapturing,moveTools,hideLocked,skinMoves,rule}, models:[{file,gamePath,excluded,hidden,hit,hitWithHidden}], pick{exclude,winner,distance,winnerWithHidden}, target{file,stale,ready,reason,grafted,hiddenForBrush,hit,hitWithHidden,claims}, click{pickRuns,picks}}`. **Meaning:** `hit` is what Studio picking uses (game-hidden parts see-through), `hitWithHidden` the same ray against every part. Each triangle's `read` (`pick`, `unfiltered`, `target`) names the mesh its index counts in. `target` is the open model's hit under the current tool's rule, with see-through flags; IMC variant switches stay hittable. `attribute` matches case-sensitively; `target.file` and `pick.exclude` are lower-cased path keys (compare case-insensitively with `models[].file`). `target.stale` is true when the brush was not armed on the last drawn frame (the model was closed or the view switched): the target shown is then the last one armed, not necessarily what is open. A grafted target (worn through a shell) is `ready` only once the brush has built it; `reason` is `not-built`, `unreadable` or `not-worn`. `click.picks` is what a left click would open now. `armed`, the target, `skinMoves` and the rule are as the last drawn frame left them — the probe brings nothing up to date, so keep the Studio window shown. Mouse-over-window and Alt are not modelled. Writes nothing; no session needed; nothing to put back. **Errors:** 400 `invalid-field`; 404 `model-not-worn`, `attribute-not-on-model`; 409 `model-ambiguous`, `not-ready`; 503 `studio-unavailable`. |
| `POST /actions/studio-open` | `{"mod":"<folder>","model":"<file or game path>","show":true}` → 200 the `/studio` body. Opens the model as picking it does; `show` brings the window up on the Studio tab. `"wear":true` then puts it on the character, as the player's click in the model list does (option on, mod on, an item equipped when the piece is not worn; auto refit leaves that mod alone for 15 s); the body gains `wear: {showing, did, message}`, and put-back restores the mod's setting and the slot. It obeys the player's setting "Wear what I pick in the Studio": with it off the model still opens, nothing is put on and `did` is `["setting-off"]`; the refusals below still come first. Refused with `wear` when a temporary setting holds the mod: `held`. Refused: `managed-mod`, `mod-not-found`, `model-not-in-mod` (the message lists the models), `model-ambiguous` (give the file), `legacy-mod`, `studio-has-edits`, `studio-busy`, `put-back-first` (a session is already recorded), `busy`, `auto-refit-busy`, `harness-stopping`. |
| `POST /actions/studio-set` | Any of `{"tool":"move\|rotate\|scale\|inflate\|deflate\|navigate\|flow","mode":"parts\|polygons\|all","view":"character\|model","mirror":b,"adjacent":b,"falloffMm":1..300,"moveSkin":b,"unlockAll":true,"lock":[label],"unlock":[label],"part":"<label>","freeze":b}`, applied in that order → 200 `{applied, locks:[{label,result}], chosen, state}`. `freeze` is a memory-only override of the Studio's Freeze character setting for the session (never saved; put-back clears it, `output.freeze`). Refused: `invalid-field`, `wrong-tool` (locks outside Move, Rotate or Scale), `no-studio-session`, `studio-changed`, `dragging`, `busy`, `auto-refit-busy`, `harness-stopping`. |
| `POST /actions/studio-drag` | One of `{"offsetMm":[x,y,z]}` (Move), `{"axis":"x\|y\|z" or [x,y,z],"degrees":d}` (Rotate), `{"factor":f}` / `{"factors":[x,y,z]}` (Scale), `{"undo":true}` → 200 `{kind, moved, nodes, worstMm, pivot, saved, status, state}`. Runs the gizmo's own drag about its pivot and saves at once. Refused: `invalid-field`, `wrong-tool`, `nothing-to-move`, `nothing-to-undo`, `no-studio-session`, `studio-changed`, `dragging`, `busy`, `auto-refit-busy`, `harness-stopping`. |
| `POST /actions/studio-comb` | One stroke of the **Hair flow** tool (set `tool: flow` first): `{"points":[[x,y,z],…],"radiusMm":1..300,"strength":1..100,"toViewer":[x,y,z],"smooth":b?}` (2–256 points in the model, metres, root to tip), `{"screen":[[x,y],…],"radiusMm","strength","smooth"?}` (viewport pixels over the live character, character view) or `{"fromUv":true}` (its **Set from UVs**) → 200 `{kind, changed, meshesAdded, meshesRefused, saved, status, sample:[{vertex, before, after}], state}`; a screen stroke adds `boneTurnDeg`, the turn between the bones under its first and last points. Saved at once and recorded for put-back; undo it with `studio-drag {"undo":true}`. Stored directions run **tip to root**, so a root-to-tip stroke is stored negated. Hair shows it by a full redraw: wait for `phase: idle` before a screenshot. Refused: `invalid-field`, `wrong-tool`, `not-hair`, `off-model`, `nothing-combed`, `studio-busy` (the directions are still being read: wait for `/studio` `flow.ready`), `no-studio-session`, `studio-changed`, `dragging`, `busy`, `auto-refit-busy`, `harness-stopping`. |
| `GET /studio/flow` | `?part=<label>[&count=1..256]` → 200 `{part, answer, vertices, sample:[{vertex, meshVertex, position, normal, flow, stored, set}]}`: a part's directions as the open edit has them, `count` vertices spread over it. `answer` is `Combable` or why it can't be combed. Read-only. 400 `invalid-field`; 404 `unknown-part`; 409 `studio-changed`, `studio-busy` (still being read: wait for `flow.ready`), `wrong-tool` (the directions are read when the tool is set to flow). |
| `POST /actions/studio-shine` | `{"percent":0..100}` (whole number) → 202 `{job, state}`. Sets the Hair flow tool's **Shine** through its own job: rewrites the red and green of every mask texture of the open hair in the mod, each from its author's original; 0 puts the author's file back. Result: `{percent, files:[{file, sha256}] (the changed textures this session has on record), left:[{file, reason}] (never changed: `OtherUse`, `LegacyMask`, `Unsupported`, `NoEncoder`), failed:[{file, reason}]}`, paths mod-relative. Recorded for put-back. Refused: 400 `invalid-field`; 409 `wrong-tool`, `not-hair`, `no-mask`, `studio-busy` (its textures still being looked up — poll `/studio` `flow.shine.note` until it is not `Reading` — or a job or unsaved edit), `no-studio-session`, `studio-changed`, `busy`, `auto-refit-busy`; 503 `studio-unavailable`, `harness-stopping`. The job fails with `write-failed` (see `failed`), `studio-changed`, `timeout` or `cancelled`. |
| `POST /actions/studio-accessory` | `{"parts":["<label>",…],"name":"<text>"?}` → 202 `{job}`. Presses the Studio's "Save the selected parts to an accessory mod" on the session's model: ticks the parts, fills the Name box, saves a NEW slotless accessory mod `<name> (<source>)` (or `Accessory (<source>)`). The source mod is never written. The job's result is `{summary: saved|refused, code, modDir, modName, registered, enabled:false, kept, parts, skinLeftOut, races, materials:[{name, file, from: mod|game}], textures:[{file, owned}] (the owned copies), textureCounts:{copied, game, missing}, files:[{file, sha256}] (meta.json included; Penumbra may re-save it), skeletons, extraBoneWithoutSkeleton, resultLine}` — `materials[].file` is the folder the material landed in, every path mod-relative. The new mod is **kept, never put back** (like install-mod's), and **left switched off**: the harness never changes the collection for good. To see it worn, hold it on with `POST /actions/mod-settings` (a temporary hold, put back). Harness-made accessories pile up in Proteus's own folder of Penumbra's mod list; the job's `modDir` and `files` hashes identify them — delete each by hand in Penumbra after checking the hashes. The result says `enabled: false`. Refused: 400 `invalid-field` (no or repeated parts, a name over 128 characters, an unknown field); 404 `unknown-part`; 409 `no-studio-session`, `studio-changed`, `studio-busy` (an unsaved edit or a save running: never flushed), `imported-piece`, `not-gear`, `only-skin`, `busy`, `auto-refit-busy`; 503 `harness-stopping`. The job fails with `material-missing`, `material-unretargetable`, `studio-changed`, `name-unusable`, `no-free-name`, `folder-exists`, `no-mod-dir`, `model-unreadable`, `write-failed`, `register-failed`, `cancelled` or `timeout`. |
| `POST /actions/studio-reconcile` | `{"reloadFirst":true\|false}`? → 202 `{job, modDir, state}`. Runs the Studio's cleanup of part switches deleted in Penumbra on the **session's** mod (never a mod named in the body), as its Refresh does, lifting the harness's own hold for this one call only (every automatic pass stays held while the session lasts). `reloadFirst` reloads the mod in Penumbra first, as its "Reload mod". The job backs the mod up whole (`PartSwitch`) before the panel call. Its result: `{summary: changed\|nothing\|held-back\|waiting-for-brush, heldBy (no-mod, legacy, vanilla, copy-registering, jobs), done:{dropped, files, blocked:[{file, feature, shown}], retry, manifestChanged}, reopened, reloaded, status, statusIsError, switches}` (`switches` as in `GET /studio`; names scrubbed). **Undone by `POST /actions/restore {"job":"<id>"}`, not by put-back.** Refused: 400 `invalid-field`; 409 `no-studio-session`, `busy`, `auto-refit-busy`; 503 `harness-stopping`. The job fails with `studio-changed` or `dragging` (after the backup, nothing else written), `penumbra-unavailable`, `legacy-mod`, `backup-too-large`, `framework-timeout` or `cancelled`. |
| `POST /actions/studio-switch` | `{"name":"<text>","parts":["<label>",…]}` → 202 `{job, modDir, state}`. Stages exactly that one switch on the session's model and presses the Studio's **Write** (its own Commit, so Write's own cleanup runs first); whatever the user had staged is put back after. The job backs the mod up whole (`PartSwitch`) first. Its result: `{ok, message (the text under Write when it refused), status, statusIsError, groupName, filesPatched, files, skipped, reconciled (as `done` above), switches}`. A refusal by Write itself (a repeated name, no room, `Parts.Write.Reconciled`, `Parts.Write.Busy`) is `ok:false`, not a job error. **Undone by `POST /actions/restore {"job":"<id>"}`, not by put-back.** Refused: 400 `invalid-field` (empty, over 64 characters or control characters in the name; empty or repeated parts; an unknown field); 409 `no-studio-session`, `busy`, `auto-refit-busy`; 503 `harness-stopping`. The job fails with `studio-changed`, `dragging`, `studio-has-drags` (a harness drag is saved in this session: put back and open again), `unknown-part` (404), `legacy-mod`, `backup-too-large`, `framework-timeout` or `cancelled`. |
| `GET /matcaps` | `[?refresh=1][&retry=1][&mod=<folder>&model=<file or game path>]` → 200 `{scanned, scanning, images:[{name,path,source: global\|proteus}], pack:{state: idle\|downloading\|ready\|failed, have, total, detail}, libraries:[{mod,name,website,group,texture,options:[{name}],selected,enabled,inherited,heldBy,providers}], model}`; with `mod`+`model`, `model` is `{model, gamePath, images:[{name,fromMod,fromPack}], parts:[{label,material,skin,onMatcap,tickable,horn,island,alphaTested}] (every part but skin is `tickable`, matcap parts too — ticked to change their matcap; on a face only `horn` parts), siblings:[{file,linesUp}] (`linesUp` against the tickable parts not on a matcap: what a new Apply reaches), group (the apply group: what an Undo here restores with it), entries:[{name,gamePaths,meshes,source,state: ok\|superseded\|edited}], materialRoom}`. `refresh=1` rescans every mod. Asking starts the download of Proteus's own matcaps (first use, as showing the pane does) into the plugin's config folder — never a mod, nothing to put back; `retry=1` re-arms a failed or finished download (QA only). `pack` is reported even with Penumbra unavailable (in the 503 body). 400 `invalid-field`; 404 `mod-not-found`, `model-not-in-mod`; 409 `model-ambiguous`, `legacy-mod`; 503 `penumbra-unavailable`, `studio-unavailable`. |
| `POST /actions/matcap-image` | `{"name":"qa-<x>.png","color":"#RRGGBB"}` → 200 `{name, path}`. Writes a generated 256×256 shaded sphere into the global matcap folder; put-back deletes it while unchanged (`matcap.images`: `deleted`, `changed`, `gone`). 400 `invalid-field`; 409 `exists`; 503 `harness-stopping`. |
| `POST /actions/matcap` | Apply `{"mod","model","parts":[labels],"image":"<name>"[,"pack":true]}` (an image name is looked up in the mod's folder, then the global one, then Proteus's own; `pack: true` takes Proteus's only) or `{…,"library":"<folder>","group","option","confirmEnable":b}` — when every named part already has a matcap, Apply **changes** those matcaps in place (the panel's Apply; there is no separate change form: `entry` is an unknown field), parts with and without one together refuse `already-matcap`; `{"mod","model","undo":true}`; `{"mod","model","forget":true}` → 202 `{job, modDir, state}` (kinds `matcap`, `matcap-undo`, `matcap-forget`), after a whole-mod backup. `result` = `{action, summary: applied\|changed\|undone\|forgotten\|refused\|nothing-to-undo (Undo/Forget only), code, resultLine, material, gamePaths, files:[{file,meshesAdded,lod0Cut}] (null for a change), materials:[{name,gamePaths,normal,alphaThreshold}] (a change: `{name,gamePaths}` of each changed matcap), drawn:{line,ours,throughFace} (a new Apply only: the panel's drawn-file line, null when the written file draws), siblingsSkipped, librarySetting, row, rowHoles, rowGlass, rowGlassTriangles, cutAlphaSet}`. **A matcap on one colour row**: add `"row":1–16` (0/absent = the whole part), `"sub":"A"\|"B"\|"both"` (default `both`); `parts` may then be left out — the parts are every whole part of `"material"` (as the model names it; default: the first that can take one), as the panel with nothing ticked; `material` with `parts`, or `sub`/`material` without a row → 400 `invalid-field`; `row`/`sub`/`material` with `undo`/`forget` → 400. A row Apply moves only the triangles touching the row onto a cut copy of the part's own material (`…_mcut<token><N>.mtrl`, redirected in every container that redirects the material — options and Combining containers included — or in default data for a folder the game serves, or in the worn folder's containers for one nothing serves) and copies them, pushed 0.6 mm in, onto the matcap material. `result.row` = `{row, sub, cut, cutAlphaSet, stale, staleReason, files:[{file, thresholdZero, containers:[{group,option,index,gamePath}], source}], normals:[{file,gamePath}], folders:[{folder, case: container\|game\|worn\|none}]}`; `rowGlass`/`rowGlassTriangles` = the part is glass (characterglass.shpk never discards, so its cut copy was moved to character.shpk: that many of the open model's triangles around the row draw solid; also in the matcap-preview view); `rowHoles` = cut-out holes inside the row's triangles (they show the matcap; also in `resultLine`); `rowFollowWarn` = the row material has colours set in Proteus that the cut won't follow. Row refusal codes: `row-empty`, `row-shader`, `row-no-normal`, `row-bake`, `row-texture-varies`, `row-file-swap`, `row-one-material`, `row-nothing-left`, `row-not-gear`, `row-vertex-alpha`, `row-mixed-threshold`, `row-ambiguous-option`, `row-glass-layout` (a glass part Proteus can't convert), `row-glass-template` (the game template unreadable), `row-unreadable` (the mod's meta.json), `row-no-source` (the material is in neither the mod nor the game); `material-cap` also when fewer than 2 material slots are free. `GET /matcaps?mod&model[&material]`: `parts[].cut`; `entries[].row` (as above, `stale`/`staleReason` set) and `state` `rowstale`; `rowFollowWarn` and `rowInfo` `{material, usedRows, usedSubRow: "A"|"B"|null}` (the rows the index map uses: pick a `row` from it; null without a colour table) for `material` (default: the first row-capable one) (the cut no longer resolves from the same source as the author's material — Undo and Apply again). Every successful job, Forget included, ends in the reload and redraw. A library that is off needs `confirmEnable` (`needs-confirm` otherwise, nothing written). Refusal codes: `legacy-mod`, `imported-piece`, `not-target`, `no-horns`, `not-horn`, `skin-part`, `already-matcap`, `regenerated-model` (earless copies only; refits and hair ports take a matcap — an Apply on a hair port ends `resultLine` with the "kept as it is" sentence), `model-layout`, `material-cap`, `not-square`, `image-unreadable`, `no-template`, `edited`, `later-feature`, `cross-kind-change`, `unknown-part\|image\|library\|option`. Request refusals: 400 `invalid-field`; 409 `busy`, `auto-refit-busy`, `studio-busy` (never flushed); 503 `harness-stopping`, `studio-unavailable`. |
| `POST /actions/matcap-preview` | The Matcaps tool's click preview on the Studio session's model (open it with `studio-open` first): `{"parts":[labels],"image":"<name>"[,"pack":true]}` or `{"parts":[…],"library":"<folder>","group","option"}` — switches the tool to Matcaps, ticks the parts as the part list does and clicks the matcap, as the pane does — or `{"end":true}`. A row preview adds `"row"`, `"sub"` and (with no parts) `"material"`, validated as on `/actions/matcap`; it pushes the cut copy of the option Penumbra resolves for the player at the cut paths only, never at the author's own. → 200 `{preview:{state: none|building|shown|note, note, drawnNote, gamePaths, row, sub, rowMaterial, resolvedFrom: penumbra|heuristic, rowHoles, rowGlass, rowGlassTriangles}, state}`; poll `GET /studio` until `matcapPreview.state` is `shown` or `note`. Writes **no mod and no collection setting**, and starts no auto refit job (#100; `autoRefit.busy` reads `true` for the ~0.75 s a walk is due after each push, change or end, so a busy-gated route may answer 409 then: retry): a Penumbra temporary mod on the player's collection redirects the open model, its new materials and textures (a library option's texture as a private copy) to files in `%TEMP%\proteus-live-brush`; put-back, Apply, Undo, Forget, a tool, model or view switch end it. Gear and accessories only: hair, tails, ears, horns and the game's own gear answer `note`. Refusals: 400 `invalid-field`; 404 `unknown-part`, `unknown-image`, `unknown-library`, `unknown-option`; 409 `untickable-part`, `no-studio-session`, `studio-changed`, `dragging`, `busy`, `auto-refit-busy`; 503 `harness-stopping`, `studio-unavailable`. |
| `POST /actions/mod-settings` with `"collection"` | `{"mod","enabled":false,"collection":"<guid>"}`: the same temporary hold, in another collection (one `/state.collections` lists, e.g. a sync plugin's). No redraw is asked for (`redrawRequested:false`): only the player's collection changes what the character draws. Put-back removes it, and its sweep covers every collection Penumbra lists. 400 `invalid-field` (not a guid, or with `permanent`); 404 `collection-not-found`. The player's own id behaves as no `collection`. |
| `POST /actions/boot-rearm` | `{}` → 200 `{rearmed, boot:{latched, step, nextDueInMs}}`. Re-arms the compositor's boot probe as a zone change does (see **Idle disk I/O checks**). Nothing to put back. 503 `harness-stopping`. |
| `POST /actions/sidecar-edit` | `{"mod","row":<n>,"diffuse":"#RRGGBB"}` and/or `"matcap":"<image name>"\|""\|null` (optionally `"group"`+`"option"`, `"sub":"A"\|"B"`, `"restoreMtime":true`) → 200 `{mode:"save", mod, before, after, readBack, matcapBefore (the row+sub that had one, as `"3A"`), matcapAfter, readBackMatcap, moved, stampBefore, stampAfter, sameLength, mtimeRestored, backup, recomposite, governed}`. `governed:true`: the active design binding drives that mod's colours, so the saved colour cannot show in the composite — check the composite on an ungoverned mod. Changes one colour row through Proteus's **own** sidecar save, after backing `Proteus/metadata.json` up; put-back restores it. A `matcap` is an overlay row matcap (one per overlay: setting one clears any other sub-row's, as the Colors picker does; `""` or `null` clears it; rows 1–16; a row the author never coloured is added). It is a bare name only — nothing is copied; seed the image with `matcap-image` (global folder) and the composite reads it from there. 400 `invalid-field` (also: neither `diffuse` nor `matcap`, a name with a path or another type, a matcap row outside 1–16); 404 `mod-not-found`, `not-a-proteus-mod`, `row-not-found` (a colour on a row with no preset); 409 `busy`, `auto-refit-busy`, `user-edit-held`; 500 `save-failed`; 503 `harness-stopping`. |
| `GET /sidecar?mod=<folder>&group=<g>&option=<o>&row=<n>` | Read-only, through discovery (and its cache): `{mod, found, rows:[{row, diffuseA, diffuseB, matcapA, matcapB}], staged}`. 404 `mod-not-found`, `not-a-proteus-mod`. |
| `POST /actions/auto-refit` | `{"enabled"?:true\|false, "pubes"?:true\|false}` (at least one) → 200 `{config, harnessOverride, effective, before, pubes:{config, harnessOverride, effective}}`. `enabled` switches auto refit, `pubes` its "Keep my body's pubes on refitted gear", for this harness session only: in memory, never saved; put-back or unload clears both (either alone counts), and put-back lists the mods refitted while either stood. 400 `invalid-field`; 409 `busy`; 503 `harness-stopping`. **Refit one worn mod now**: `{"refitWornNow":true,"mod":"<folder>"}` → 202 `{job, mod, state}` (kind `auto-refit-now`): "Refit what I'm wearing now" for the pieces worn from that mod only, after a whole-mod backup (restore by job). `result` = `{finished, pieces:[{slot, gamePath, outcome: done\|timed-out\|not-enqueued:<reason>, option, from, to, seam, targets:{<slot>:{dir, rel}}}]}` — check `targets` against the pairing you meant to test before measuring. Put-back puts the mod's collection setting and the auto refit preference back while still as the job left them (`autoRefit.preference`: `restored\|changed\|skipped-busy\|skipped-running\|recorded-before-finish\|failed\|none` — `skipped-running` while the job still runs, `recorded-before-finish` when it timed out or was cancelled: its Before is kept in `backups/<session>/autorefit-preference.json`; `autoRefit.jobBackedMods` names the job to restore by). Job errors: `auto-refit-busy`, `nothing-enqueued` (with `result.pieces`), `framework-timeout`, `cancelled` (the harness stopped mid-wait), backup codes. 400 `invalid-field`, `mod-not-worn`; 404 `mod-not-found`; 409 `busy`, `auto-refit-busy`, `auto-refit-off`, `no-collection`, `collection-changed`; 503 `record-failed`, `harness-stopping`, `penumbra-unavailable`. A piece worn from one of auto refit's own refit options (#122) is traced back to the author's file and remade from it, or switched back to the author's selection when the garment needs no refit; a size made by hand or by the size set is traced the same way, and left alone when it is already the size chosen. One that cannot be traced only has another size of its own group switched on, when that is the one chosen ("left as it is (<code>)" in the log and a line under the setting otherwise); an accessory, or a file the record does not name, is `not-enqueued:skipped:OwnRefit:<code>`. `<code>` is one of `proteus-mod`, `unrecorded`, `unreadable`, `edited` (another feature changed the refit in place: undo the later edits first), `no-before`, `no-source-option`, `no-author-file`, `ambiguous`, `unsafe-path`. A piece itself shown from a Studio live preview is never listed (it does not resolve into the mod); a shoe, glove or accessory whose chest or legs piece is previewed is `not-enqueued:skipped:PartnerPreviewed` (end the preview and refit again); a piece left because its part, or the part it is sized by, is set to None in Settings is `not-enqueued:skipped:PartNone`; check the "remaking it from the author's …" / "left as it is (…)" / "switched back to the author's …" log lines, not just `done`. **Undo for one worn mod**: `{"refitWornUndo":true,"mod":"<folder>","slot"?:"_top"}` → 202 `{job, mod, state}` (kind `auto-refit-undo`): auto refit's "Undo for what I'm wearing" for that mod's worn pieces only (only its slots cancelled), or with `slot` (`_top`, `_dwn`, `_glv`, `_sho`, `_nek`, `_ear`, `_wrs`, `_rir`, `_ril`; anything else, or without `refitWornUndo`, 400 `invalid-field`) the one piece, as a row's Undo in Settings, after a whole-mod backup (restore by job); never deletes a mod. `result` = `{finished, message, groupsBack:[group…], pieces:[{slot, gamePath, removed:[option…], groupsBack:[group…], declined}]}`; put-back as for `refitWornNow`. Errors: 400 `invalid-field`, `mod-not-worn`, `managed-mod`; 404 `mod-not-found`; 409 `busy`, `auto-refit-busy`, `no-collection`, `collection-changed`; 503 `record-failed`, `harness-stopping`, `penumbra-unavailable`; job `auto-refit-busy`, `framework-timeout`, `cancelled`, backup codes, plus job `nothing-undone` (nothing removed and no group switched back), `auto-refit-undoing`, and 409 `proteus-made-mod` (a mod Proteus made: refused). `refitWornNow` and `refitWornUndo` never together (400 `invalid-field`). |
| `POST /actions/output-lock` | `{"files":["textures/ss_*_*.tex"],"ms":1..120000}` (hold the files), `{"files":[…],"failMoves":1..60}` (fail their next moves) or `{"release":true}` → 200 `{mode:"lock", held:[{file,bytes}], untilUtc}` / `{mode:"fail-moves", patterns, failMoves, untilUtc}` / `{released:[file], movesLeft}`. Paths are into Proteus's **own** output mod: `textures`, `materials` or `models`, a slash, and a leaf that may hold `*`. `ms` holds up to 32 existing files read-only (no write or delete sharing): a replace fails as when the game holds them — but shell output is content-addressed, so a changed shell writes a new name and an `ms` hold cannot block it (use `failMoves`). `failMoves` makes the next N moves of matching files into place fail with a sharing violation (patterns may name files not yet written); only moves into Proteus's own output folder are ever failed, never a user's mod. One set at a time; released at expiry, on release, at put-back, on `off` and on unload. 400 `invalid-field`; 404 `no-match` (`ms` only); 409 `locks-held`; 503 `harness-stopping`. |
| `POST /actions/shell-fault` | `{"shell":"ss_1"\|"any","slot":"norm\|mask\|id\|base\|catc" (default norm),"until":"auto-redraw\|put-back"}` or `{"clear":true}` → 200 `{armed, shell, slot, until}` / `{cleared, recomposite}`. Every publishing composite while armed leaves that shell texture out of Proteus's own manifest, so the shell's material fails to load and the shell is partly drawn. `auto-redraw`: healed just before Proteus's automatic redraw (manifest rebuilt from the live one, manipulations kept), so the redraw draws it; `put-back`: stays withheld, so the named message follows. Clear, put-back and `off` clear it and recomposite; an unload or a stop off the framework thread clears it without one (the next composite after reload publishes in full). Never counts as a write failure. 400 `invalid-field`; 409 `fault-armed`; 503 `harness-stopping`. |
| `POST /actions/auto-redraw` | `{"enabled":true\|false}` → 200 `{config, harnessOverride, effective, before, recomposite}`. Switches auto redraw for the compositor for this harness session only: in memory, never saved; put-back or unload clears it. Switching it back on recomposites (`recomposite: true`), as the Settings checkbox does. 400 `invalid-field`; 503 `harness-stopping`. |
| `POST /actions/emote` | `{"emote":"sit"\|"groundsit"}` → 200 `{applied, emote, mode, settled}` after ~3 s. Plays an allowlisted looping emote (other players see it). 400 `emote-not-allowed`, `invalid-field`; 409 `busy`, `no-player`, `emote-blocked:<condition>`, `emote-unavailable`, `emote-busy` (already in an emote loop), `emote-table-changed`; 429 `emote-settling` (one every 3 s; or still sitting down / standing up); 503 `harness-stopping`. See **Poses and the camera**. |
| `POST /actions/camera` | `{"yaw":deg,"pitch":deg,"distance":m}` (any of them; yaw relative to the character's facing, 0 = in front, 180 = behind) → 200 `{applied:{yaw,pitch,distance}, settled:{…}, clamped:[field…]}` after ~0.5 s. 400 `bad-value`, `invalid-field`; 409 `busy`, `camera-unavailable` (GPose, a cutscene, no camera); 503 `harness-stopping`. |
| `POST /actions/posedump` | `{"label":"[a-z0-9-]{1,32}"}` → 200 `{folder, bones, models}` (folder relative to the harness data folder). 400 `bad-label`; 409 `exists`, `no-player`; 429 `posedump-settling` (one every 5 s). Never refused by `busy`. |
| `POST /actions/install-mod` | `{"pmp":"<absolute path to a .pmp>"}` → 202 `{job}`; the job's result is `{modDir, candidates}`. Penumbra's own installer (`Penumbra.InstallMod.V5`, §6 H3 of ipc-contract.md) imports the pack into its mod root; the job waits up to 60 s for a new mod carrying the pack's meta.json `Name`. Proteus writes and deletes nothing under the mod root, and the installed mod stays (never put back). 400 `invalid-field` (not an absolute .pmp path, no meta.json `Name`, an unknown field); 404 `not-found`; 409 `exists` with `modDir` (a mod of that name is already listed: nothing installed, reuse it), `busy`; 500 `install-failed` (Penumbra's code); 503 `penumbra-unavailable`. The job fails `install-timeout` (look in `/state` before installing again: Penumbra may still be importing) or `install-ambiguous` (`candidates`). |
| `GET /jobs/{id}` | `{id, kind, modDir, state: queued\|running\|done\|failed\|cancelled, progress, backup, reloaded, redrawRequested, redrawObserved, autoRefitFollowed, result, restored, error}` |

`mod` is the **folder name** Penumbra keeps the mod in (case-insensitive), never its
display name. Body keys are the size set's (`neolithe, bibo, rue, yab, yab-buff, tre,
rosaline, tbse, tbse-x`); `<men's key>@women` makes a women's mod's men's versions.

Poll a job until `endedAt` is set:

```bash
JOB=$(curl -s -H "$H" -H "Content-Type: application/json" -d '{"mod":"My Outfit","bodies":["rue"]}' \
      http://127.0.0.1:$PORT/actions/refit | python -c "import json,sys;print(json.load(sys.stdin)['job'])")
curl -s -H "$H" http://127.0.0.1:$PORT/jobs/$JOB
```

```bash
curl -s -H "$H" -H "Content-Type: application/json" \
     -d '{"mod":"My Hair","hair":"chara/human/c0201/obj/hair/h0005/model/c0201h0005_hir.mdl","races":["c0101"]}' \
     http://127.0.0.1:$PORT/actions/hair-port
```

A hair job's `summary` is `ported` when it hair-ported at least one race (`hair-ported` in your notes means that).

Job `error.code` is one of `legacy-mod`, `mod-unreadable`, `hair-not-in-mod`, `framework-timeout`, `backup-too-large`,
`insufficient-space`, `backup-failed`, `run-failed`, `restore-failed`, `cancelled`,
`after-change-skipped`, `reload-failed` (Penumbra refused the reload: the files are as reported, the game may not
match them until Penumbra reloads its mods — tell the user), `manifest-in-use` (another program holds the mod's
`meta.json`: nothing was written; close it and retry), `reload-skipped` (the files are written, but `meta.json` was held
at the end, so Penumbra was not asked to reload; `reloaded` is null too when a run wrote nothing) — or `internal`, which is a harness bug: report it as a
finding.

Only one job runs at a time (409 `busy`), across `off`/`on` too: `on` is refused while
a cancelled job is still stopping. A **plugin reload** mid-job is not covered — the old
instance's job may still be writing while the new one listens — so never reload the
plugin while a job runs; wait for its `endedAt`. Refit, restore and hair port are refused with 409
`auto-refit-busy` while auto refit is working.

`hair-port-busy` (409): a **hair port** is refused while the hair watcher examines the worn hairstyle, runs a check, or
owes one (`/state hairPort.busy`) — retry; `busy` flickers after every redraw, and an owed check can hold for about 30 s.
A **refit or restore** gets it only for a hair mod while the watcher is examining or checking right now
(`hairPort.worn.busy`, `hairPort.check.running`); an owed check (`check.owed`) **never blocks a restore**, and a
garment mod never waits on the hair watcher.

Reasons (`refused[].reason`, `stateText`, `resultLine`, `otherSexNote`) are in the game's language: assert on the
codes (`state`, `skippedRaces[].reason`, `summary`).

## You must back up and restore every mod you touch

**Never edit a mod's files yourself — only through the harness.** Every refit and hair
port backs the mod up before it writes, and **you must restore every mod you refitted before
you finish** — and every mod you hair-ported (a `hair-port` or `hair-remove` job id restores it too) — whatever the
outcome:

- **Restore by job:** `{"job":"<refit job id>"}` puts the mod back as it was just
  before that refit. To undo several refits, restore newest first, or restore the
  first refit's job.
- **Restore by mod alone:** `{"mod":"<folder>"}` restores the *oldest* refit backup
  of this harness session. That is the original **only when
  `restored.olderSessionBackups` is empty**; otherwise an earlier session (before a
  plugin reload) also backed the mod up — restore the right one by its explicit
  backup id. `restored.skippedNewer` lists this session's newer backups it passed
  over.
- Every restore first takes a **pre-restore snapshot** of the mod as it is, so a
  restore never loses anything. If it fails partway (`restore-failed`), the snapshot
  is named in the error (and `restored.files`/`deleted` are null: how far it got is
  not known); **retry** — it simply runs again.
- `restored.changedSinceJob: true` warns that something else changed the mod after
  the refit (null = not known). It never refuses the restore.
- An incomplete backup (a crash mid-copy) is never restored: `409 backup-incomplete`.
- **What restore does not cover:** collection selections that pointed at an option
  the refit added (they are left pointing at an option that is gone), and Proteus's
  own state outside the mod (auto-refit records). Tell the user if you changed a
  selection.

**Where backups live:** `$APPDATA/XIVLauncher/pluginConfigs/Proteus/test-harness/backups/<modDir>/<backupId>/`.
The harness never deletes or overwrites a backup; the user may delete them by hand.
(The one exception is inside the mod: the Studio's own `meshvolume-backup`, which a
harness Studio drag created and put-back's Undo saved changes removes — see
*The Studio*.)

## You must put back every equip and hold

Equips and holds change the shared character for everyone, so:

- **Call `POST /actions/put-back` before you finish**, check every entry, and retry
  any `failed` one (only failures stay recorded). Results: gear `restored` /
  `changed` / `failed`; holds `cleared` / `changed` / `gone` / `failed`.
- `changed` means something else took the slot or the mod over since (the player, a
  design, automation, a Proteus carrier, another plugin's hold): the harness left it
  alone. Tell the user.
- Holds are Penumbra temporary settings, never saved to the collection. A mod
  another plugin already holds answers `held-elsewhere`; the harness never touches
  that hold. A slot holding a Proteus invisible carrier answers `carrier-slot`.
- Auto refit and the gear shader upgrade still react to what you equip, and
  put-back does not undo *their* writes: hash the worn mods first and clean up as
  the shader upgrade section says.
- Confirm what is **drawn** in `/state.models`, not `/state.gear`: Glamourer's
  restricted-gear protection can draw a different model than the worn item.
- **One in-game QA at a time when you equip or hold.** Before each assert, check
  that `/state.harnessChanges` lists only your entries and that `/state.session` is
  unchanged. A changed session means the plugin reloaded, and put-back already ran
  at unload: set your state up again and report it.
- `off` and plugin unload put back on their own (an unload off the framework thread
  cannot, and logs what it left).
- Start with a smoke check: one equip and put-back of one slot, one hold and
  put-back, with `/state` read before and after each.

### Checking other sizes

A mod's size (or any option) can be switched for the check through the hold's
`"options"` — never saved, removed by put-back. A worn mod switched this way is an
equip as far as auto refit, the gear shader upgrade and Gear variants are concerned,
and put-back does not undo their writes, so:

- Send group names with non-ASCII characters as ASCII escapes: an em dash is `\u2014`
  (`"Body \u2014 Valentione Skirt / Model(s)"`). Windows PowerShell 5.1 does not send a
  plain string body as UTF-8; a body file read as UTF-8 also works.
- First `POST /actions/auto-refit {"enabled":false}` for the session, and check auto
  redraw is effectively on (`POST /actions/auto-redraw {"enabled":true}` for the
  session if not).
- Copy the mod's `meta.json`, group files and `Proteus/` to the scratchpad (the whole
  mod if it is small) and hash every file, and every other mod you hold (body mods
  too; a worn hat or hair mod as well). Record whether `Proteus/shaderupgrade.json` or
  `Proteus/variantrepoint.json` existed before you start.
- Baseline: the legs (or the slot's) row of `/state.models` — its `loaded` and
  `resolved` — is the option file the mod's `meta.json` maps for the selection the
  collection has. If another mod serves it, stop and report what does.
- Per option: hold it, wait for `compositor.phase` `idle`, `autoRefit.busy`,
  `variantRepoint.busy` and `shaderUpgrade.busy` false, and `redraws.count` to rise
  since the hold; then poll the row's **`loaded`** file (`slot` ≥ 0) for up to 10 s
  until it is that option's file — still another file after that is a mismatch; a row
  that never settles is reported as `timed-out`. A screenshot counts as drawn only if
  it shows the piece; otherwise that option's look is UNVERIFIED.
- To judge fit on another body, prefer holding the worn body mod off (`enabled:false`)
  and the target body on over a priority stack, and say which you used. That covers
  the piece's shape only: skin look and UV on that body stay UNVERIFIED.
  A body mod Proteus's own design restore holds (an active design binding) answers
  `held-elsewhere` with or without `options`: then raise the target body by priority
  instead (it outranks Proteus's composited skin textures, so the skin look is not
  representative) and say so.
- If any file of a held mod, its `meta.json` or a `Proteus/` record changed: **STOP and report**.
  Never run `undoWorn` on a mod that held shader-upgrade or Gear-variants state
  before the session: it would undo the user's own earlier work. The scratchpad copy is
  the restore.
- Back and side views need a camera route (#125): UNVERIFIED.

## Design bindings

`GET /bindings`, `POST /actions/glamourer-apply`, `POST /actions/binding-edit` and
`/actions/mod-settings` with `"permanent": true` let you drive design binding as a
player does: apply a Glamourer design, edit a live colour, change a Proteus mod's
own setting. The harness never writes the binding store (`design_bindings.json`) or
a mod's files: there is no harness Update, and **Reset to defaults**' rewrite of the
mod's metadata is not driven (only its live half, `clear`). Those stay UNVERIFIED for
the user, and so do automation, zone changes and relogin (no route drives them).

- **An IPC apply is not quite a UI apply.** Glamourer marks the state's source
  `IpcManual` instead of `Manual`, and may not re-assert a design's associated mod
  temporary settings. Temporary settings a restore cleared (another plugin's, with
  "Restore every mod on the character" on) are not put back by the harness: their
  owner re-asserts them on its next apply. Report a difference that may come from
  this as such, not as a Proteus defect.

- **Record first.** Before the session's first change that outlives the game (a
  design apply, whose restore writes Proteus mods' permanent settings, or a
  `permanent` write), the harness writes the Before values to
  `test-harness/backups/<session>/binding.json`: the Glamourer state, the carriers,
  the live binding state and every configured mod's own setting in the collection. If it cannot,
  the change is refused with 503 `record-failed`. Put-back is the undo; the record is
  for recovering by hand if put-back never ran (a crash, an unload off the framework
  thread). A later binding session in the same harness session writes
  `binding-2.json`, `binding-3.json`…: none is overwritten. With "Restore every mod on
  the character" on, a design apply's restore writes other mods' own settings too;
  every mod whose own setting changed is recorded and put back (back to inheriting
  when it had no setting of its own). Never copy the record's content into a report.
- **Refusals.** A design apply is refused while a per-mod preset is pinned
  (`presets-pinned`: the apply would drop it for good), while harness equips are
  recorded (`put-back-first`: put back, then apply, then equip), when the character's
  collection changed since the session began (`collection-changed`, also for
  `permanent`: put back first), when the design
  would change race, gender, clan or body type (`model-change`), and while any
  automatic writer is switched on: auto refit, the gear shader upgrade, Gear
  variants, Fit hair automatically or Auto Hat Compat (`auto-writers-on`). Those
  write into worn mods after the apply and put-back cannot undo that. Pass
  `"allowAutoWriters": true` only when you will hash the worn mods first and clean up
  as the shader upgrade, Gear variants, hair and auto refit sections say; with Fit
  hair automatically on, a design that changes the hairstyle is still
  `model-change`.
- **Settling.** The apply answers only once the compositor and every automatic
  writer are quiet (at most the redraw wait; `settled:false` otherwise: wait and
  re-read). While it settles, every change route and put-back answer 409 `busy`:
  wait for the apply's answer before sending anything else.
- **The echo window.** For 2 s after a restore Proteus ignores the next design
  apply as its own echo (`echoWindowOpen`, `echoMsLeft` in the apply's answer and
  `/bindings`). Between any two applies wait until `echoWindowOpen` is false (at
  least 2.5 s) and `compositor.phase` is `idle`, or the second apply is swallowed and
  your check fails, or passes, for the wrong reason.
- **Put-back** stops the restore's deferred work first, then puts the Glamourer
  state back (carrier slots left alone) and re-reads it: `glamourer` is `restored`,
  `partial` (something, such as advanced dyes, did not come back), `changed`
  (someone applied something since: left alone), `failed` or `none`. Only after
  `restored` (or `none`) does it write back each `permanent` setting and the `live`
  binding state, so the character never wears one look with another's binding:
  after `partial` or `failed` they are `skipped-inconsistent` and stay recorded for the
  next put-back; after `changed` they are `skipped-inconsistent` and dropped for good
  (the log names the record holding their Before values: tell the user). Each is
  restored only while it is still what the harness left (`changed` otherwise). Retry
  once; report what is left. `/state.harnessChanges.binding` shows the session (null
  when none).
- **Script** (AC-binding-reapply). Read `/bindings` first and note `active`,
  `storeSha256` and each `sha256`; pick a governed mod M with live rows
  (`?mod=M&group=G&option=O`). (1) `binding-edit` a row to `#FF00FF`, then
  `glamourer-apply` the active design: `/log` shows `finalized=DesignApplied` and
  "re-applied — restoring its binding", `live` equals `stored`, `storeSha256`
  unchanged. (2) `permanent` a captured Proteus mod off, re-apply: it is back on. (3)
  edit, `equip` a slot, hold another mod: the edit stays, no "re-applied" line, then
  put back. (4) an unbound design whose fields don't overlap the active one's:
  "another design applied over", the edit stays. (5) edit, `clear`, re-apply: `live`
  equals `stored`. Finish with put-back and check `storeSha256`, each `sha256`,
  `active` and `live` equal what you read first.

Example (a variant case): hold the competing mod off, equip the model, assert, put
back:

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"mod":"Equinox","enabled":false}' http://127.0.0.1:$PORT/actions/mod-settings
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"slot":"Body","set":317,"variant":2}' http://127.0.0.1:$PORT/actions/equip
# ... wait for the compositor and auto refit to be idle, assert in /state.models ...
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{}' http://127.0.0.1:$PORT/actions/put-back
```

## Gear bindings

`GET /bindings/gear` and `POST /actions/gear-binding` drive gear bindings (a worn piece
brings its bound Proteus mods' settings and colours; a bound design wins). The harness
never writes the saved store (`gear_bindings.json`): its bindings are **session-only**,
and `enabled` is a session override of the saved toggle. A bind on an item with a saved
binding is refused (`stored-binding`). There is no harness Apply or Update: the row
buttons stay UNVERIFIED for the user.

- **What is recorded.** Every gear-binding change is recorded first (`binding.json`).
  An equip while gear bindings are on and any binding exists records first too, because
  the settle after it may write mods. While the harness has anything recorded, each
  permanent write gear bindings make is recorded like a `permanent` write
  (`binding.permanent[]`) and put back while still as left. With nothing recorded,
  gear writes are never recorded.
- **Put-back** first holds gear bindings (`mode: held`, any due settle cancelled, so
  put-back never answers `busy` for it), drops the session bindings and the session
  toggle, and rolls the gear engine back to the state it had before the session's first
  recorded change. It then puts everything else back and releases the hold in a
  `finally`: the re-equips are absorbed (`lastDecision.outcome: absorbed-put-back`, no
  re-apply), and the release work releases pre-session pieces that are no longer worn
  as taking them off would: put back, handed over or switched off
  (`lastDecision.released[]`, unrecorded writes). `gearBinding.release` is `armed`
  (released with the release work), `owed` (a gear write is still recorded: the release
  work waits) or `none` (nothing was quiesced). **Repeat a put-back that failed part-way
  or answered `gearBinding.release: "owed"`**, then check `releaseOwed` is false. A
  `gearBinding` whose counts are `null` means the quiesce threw after holding: read the
  "gear-binding quiesce failed" log line and report it.
- **Edits.** `binding-edit` on a mod a worn piece's gear binding drives is refused
  (`gear-binding-driven`).
- **The design-apply gate.** Before every bound-design apply in this script (Part B
  steps 2–3, and any you add), `GET /bindings/gear` and run the apply only when it shows
  `ledger: []` and `snapshotLedger: 0`. In Part B check it **before** the bind: binding a
  worn piece records its mods that are on, and after it a record owned by the session's own
  piece is allowed. Otherwise skip those steps and Part B step 4, and say in the report that they were skipped because a pre-session piece owned a mod
  or the harness snapshot held its record.
- **Known limit.** A bound-design takeover during the session (harness-caused or not)
  ends the gear put-back records of pieces applied before it, and put-back does not
  restore them. A mod such a piece changed is put back to that piece's value and keeps
  it even once the piece comes off; its value from before the piece went on is not
  recovered. That is why the gate exists.
- **Script** (AC-gear-bindings). Preconditions: legs L0 worn, another legs item L1, a
  Proteus mod M that is **on**, bound designs D1 (Legs = L1) and D2 (Legs = L0). Note M's setting
  (`/bindings?mod=M`) and `storeSha256` first.
  - **Part A:** (1) `{"enabled":true}`, then bind Legs (L0) with M: `ledger[]` shows M
    owned by Legs with `turnsOff: true`, and M's setting is unchanged. (2) Equip L1:
    `put-back`, step `switched-off`, M off with its options and priority as they were,
    `ledger: []`. (3) Equip L0: `applied`, M on, `turnsOff: false`. (4) Equip L1:
    `put-back`, M off, `ledger: []`. (5) `put-back`:
    `gearBinding.quiesced`, `gearBinding.release: "armed"`, `mode` back to `running`, M as
    noted. The re-equips' outcome follows the saved toggle: `absorbed-put-back` when it is
    on, `skipped-off` when it is off (put-back drops the session toggle first).
  - **Part A2** (only with a saved gear binding on a worn piece and the saved toggle on;
    otherwise skip it and say so): equip another item in that slot, then the bound item
    again; `binding.permanent[]` lists the binding's mods; `put-back` restores them;
    check `gearBinding.kept`/`rolledBack` and `lastDecision.released`.
  - **Part A3** (a Proteus mod that ships its own models, on, bound to L0): steps 2 and 3
    each redraw the character once ("these ship their own files; redrawing" in the log)
    and the piece shows the right model each time. An overlay-only M logs no such line.
  - **Part B:** (1) `{"enabled":true}`, check the gate, then bind. (2) `glamourer-apply`
    D1: `absorbed-design`. (3) `glamourer-apply` D2: `absorbed-design`, `active: []`,
    `ledger: []`, `snapshot: false`, `snapshotLedger: 0`. (4) `put-back`:
    `gearBinding.rolledBack: false`, and the release writes nothing.
  - Finish with `storeSha256` unchanged and M as noted.
- **UNVERIFIED for the user:** the hand-over to a bound design (AC-3); row Apply and
  Update (AC-8), Apply on "colours only", the greyed buttons while off, and two or three
  pieces sharing a mod in each order; game-sourced Armoury and gearset equips;
  automation and its 5 s cap; logout and relog (with automation on, a bound piece in the
  character's own gear must not switch its mods off); a carrier taking a bound accessory's
  slot as it comes off; and the look of the Bindings tab, the
  bind popup, slot labels, the colour editor's notice and the Mods tab tint.

## The Studio (Move, Rotate, Scale)

The Studio routes drive the Studio panel through the code its controls run: a drag
goes through the gizmo's own begin, place and finish, and is **saved into the mod**
at once (the brush save, which keeps the author's original in the mod's
`Proteus/meshvolume-backup`). So:

- **Pick a mod with no saved Studio edits** (`studio-has-edits` otherwise), and not
  one the user is editing: `studio-busy` means the Studio has their drag, stroke or
  unsaved edit, which the harness never flushes. Wear it if you want screenshots.
- **Hash the mod's files before you start, and check them after put-back.**
- Put-back closes the harness's model without saving, puts the files back with the
  Studio's own **Undo saved changes**, restores the Studio's settings, locks and the
  model that was open, and closes the window if `show` opened it. It reverts only
  what is provably the harness's: every file the Studio record lists must be one a
  harness save wrote and still hash as it wrote it, and the model must be untouched in
  the Studio. Otherwise it reports `files: changed` / `panel: changed` with the
  reason (`hash-changed`, `not-harness-saved`, `model-edited`, `save-owed`,
  `drag-open`, `applying-sizes`) and touches nothing; tell the user, who can press
  Undo saved changes. `failed` with `still-patched` is retried by the next put-back;
  `blocked:<feature>` means a later feature (hat fitting, part switches) changed the
  same model: undo that first, most recent first, as the Studio says, then put back
  again.
- A session left recorded (`changed` or `failed`) keeps refusing a second
  `studio-open` (`put-back-first`), and design binding's apply, until a put-back
  ends it or the harness is switched `off`.
- If the user opens another model meanwhile, or edits the harness's model (a
  brush, a save owed, a file that no longer hashes as the harness wrote it),
  `studio-set` and `studio-drag` answer `studio-changed` and change nothing; put
  back then. Put-back still reverts the harness's files when it may, reloads that
  mod by name, and leaves the user's panel as it is.
- `moveSkin:true` answers before the skin binding is built: poll `GET /studio` until
  `effective.followReady` and `effective.skinMovesNow` are true before a drag that
  should carry skin (until then skin stays put, as in the panel).
- Locks (`lock`, `unlock`, `unlockAll`) are set only under Move, Rotate or Scale
  (`wrong-tool` otherwise): Body size's holds are never touched.
- A drag whose save fails answers `saved: false` and is taken back at once, so it
  is never written into the mod later.
- After a drag, wait as after a refit: `autoRefit.busy == false` and
  `compositor.phase == "idle"`. Auto refit and the hair watcher react to the save,
  and put-back does not undo their writes.
- Drive it from PowerShell with JSON bodies read from a file (Git Bash rewrites
  path-like arguments).

All-mode recipe: open with `show`, `{"tool":"move","mode":"all"}`, lock one part,
read `all` and `effective` (mirror and adjacent off), drag `{"offsetMm":[0,20,0]}`,
check `moved`, `nodes` and a screenshot, `{"tool":"rotate"}` and
`{"axis":"y","degrees":30}`, `{"tool":"scale"}` and `{"factor":1.2}`,
`{"undo":true}`, then put back and compare the hashes. Still UNVERIFIED after
that: only the visual judgement of the handle against a whole garment on a posed
character, and the radio row in German and Russian (screenshot both for the user).

Hair flow recipe: wear a hair mod that ships its own mask, open its model with `show`,
`{"tool":"flow"}`, wait for `flow.ready` and `flow.shine.note: null`. Photograph each of:
the author's hair; a comb (or `{"fromUv":true}`) alone; `studio-shine` 100 alone (after
`{"undo":true}`); both; `studio-shine` 0 with the comb kept. The last must match the comb
alone. Pale and low-gloss hair shows little: use a dark hair colour. Put back and compare
the hashes of the model **and** the masks. Put-back hashes every mask, so it can stall the
game for a moment on a hair with very large ones. For a posed check, hold an emote that
turns the hair's bones and comb with `screen`; below about 15 `boneTurnDeg` the posed
mapping is UNVERIFIED.

### Freeze character

The brushes and Move/Rotate/Scale hold the character still in character view
(`/studio.freeze`). It holds only while the character **stands** in normal mode and is
not busy (`busyReason` names why: a sit, an emote, combat, an NPC, a cutscene — the AFK
idle camera counts as one, `WatchingCutscene`). A parasol does not stop it.
- **Still:** `state == "frozen"`, `held` non-empty, each held slot's `slotSpeeds` entry 0;
  compare `pose.kosi`/`pose.seboB` across reads (`pose.kao` is information only: the
  head's look-at and physics bones still move).
- **Let go:** model view, Toggle parts, closing the window or put-back → `idle` within
  about 300 ms, `lastRelease.restored ≥ 1`, the bones moving again.
- **Override:** `studio-set {"freeze":false}`, then re-read `GET /studio` (the set's own
  answer is taken before the freeze's next update) → `state == "off"`; put-back answers
  `output.freeze.result == "cleared"`.
- `learned` lists the timelines learned as idle (slot 0 within ~10 s of standing still);
  `unknownReleases` counts freezes let go for an action. A one-shot emote cannot be
  played (the `emote` allowlist is sit and groundsit), so that check is the owner's.

### Picking past hidden parts

A click on the character picks the nearest worn model the game **draws**: parts a model
switches off (an attribute or IMC variant off) are see-through to picking, and to the open
model's brush, part click and Move pick (except IMC variant parts, which Toggle Parts turns
off and must stay clickable). Check it with `GET /studio/pick-probe`:
1. `GET /state` first (a hold can wake the automatic writers: wait for `autoRefit.busy`,
   `hairPort` and the compositor to be idle). Note the worn models and whether the hair is
   `…/hair/h0181/…`.
2. Find a hidden part in front of something: probe each worn model (`?model=<file>`) and
   read `models[].hidden` — nothing needs to be armed or open for this. For a model with
   hidden names, probe `?model=<it>&attribute=<one hidden name>`, varying `index`, until
   that model's `hitWithHidden` is set, its `hit` is null and `pick.winnerWithHidden` is
   that model. If nothing worn hides a part in front of another garment, hold a mod option
   that switches one off (`/actions/mod-settings`), check `/state` again and repeat.
3. **Pick:** `studio-open` a worn garment that is neither the hidden-part model nor the one
   behind it (`show: true`), `studio-set {"tool":"navigate","view":"character"}`, probe the
   ray: `armed.pick` true, `pick.winner` not the hidden-part model, `click.picks` =
   `pick.winner`. `?model=<the garment behind>` → `pick.winner` is it. Cross-check with
   `/screenshot` at `ray.screen`.
4. **The open model:** put-back, redo the holds, check `/state`; `studio-open` the
   hidden-part model itself (`show: true`, navigate, character view) and probe the same ray:
   `target.hitWithHidden` set, `target.hit` null (or a farther drawn part), `target.claims`
   false, `click.pickRuns` true, `click.picks` not the hidden-part model.
5. **IMC variants stay clickable:** put-back; open as the target a worn model with a part off
   by an IMC variant attribute (`atr_?v_?` in `models[].hidden` — e.g. hold "BWM - Spike Heels
   with stockings - no strap" with the stocking off), navigate, character view, probe
   `?model=<it>&attribute=<that atr_?v_?>`: `target.hit` set, `target.hiddenForBrush` without it.
6. **The reported case (Peek-a-Bangs),** only if step 1 showed `/hair/h0181/`: `mod-settings
   {"mod":"[HS] Cultist - Peek-a-Bangs","enabled":true,"options":{"Races":["<your race's option>"]}}`
   (its default data turns off `atrx_peek_side`, `atrx_peek_pin1`, `atrx_peek_pin2`), then steps
   3 and 4 with `model=h0181&attribute=atrx_peek_side`. Otherwise report it UNVERIFIED: the
   harness cannot set the hairstyle.
7. `POST /actions/put-back`.

### Part switches deleted in Penumbra

`studio-reconcile` and `studio-switch` write into the session's mod (its models,
`meta.json` and `Proteus/parts.json`). Each job backs the whole mod up first. They are
**undone by `POST /actions/restore {"job":"<id>"}`, not by put-back**: put-back
neither lists nor restores them. Use an installed copy of a mod, never the user's own.

- **Survey (read only).** For each mod: `studio-open`, `GET /studio`, `put-back`.
  Count the recorded switches whose `liveBy` is exactly `["clear-beside-unknown"]`
  (kept only because a known mask has the bit clear next to an unknown alternative)
  and report them with their items. A mod with saved Studio edits is refused by
  `studio-open` (`studio-has-edits`): list it as not surveyed.
- **Recipe.** `studio-open` the copy; `studio-switch {"name":"Bow","parts":["1.1"]}`
  (keep the job id); delete that option (or the whole group) in Penumbra by hand, or
  have the user do it; `studio-reconcile {"reloadFirst":true}`; check `done.dropped`,
  the part's `authorSwitched` (false) and `switches` in `GET /studio`; then
  `studio-switch` again on the same part and check the item has exactly one switch on
  it. A file the game holds is listed in `done.retry`; a second `studio-reconcile` once
  it is released clears it.
- **End.** For every mod touched: `put-back`, then
  `POST /actions/restore {"job":"<the first part-switch job id for that mod>"}`, and
  compare the mod's hashes with the ones taken before.

## Matcaps

The matcap routes run the Studio's Matcaps tool through the panel's own entry
points, after a whole-mod backup. A library's option is a **permanent** collection
setting of a third-party mod: its Before is written to the session record first and
put back at put-back (in `matcap.settings`) while it is still what the harness left.

- **Restore every job** (`POST /actions/restore {"job"}`) and **put back** when done;
  a seeded `qa-` image is deleted then too.
- The first steps are the in-game gates; do them before anything else:
  - **G2 (looks right):** read `/state` and its character `code` (`c1401` …, never
    the customize byte). Seed an image (`matcap-image`), apply it to a gear part, a
    hair mod's part and a lace or fringe part (alpha-cut), screenshot each. Au Ra
    horns are **face** parts (see the plan's AM-7): with a non-Au Ra character, or no
    installed face mod with horns, the in-game half of horns is **UNVERIFIED**;
    Viera ears likewise need a Viera character.
  - **G2 hair ports:** port the worn hairstyle to your race (`POST /actions/hair-port`,
    or use a port that already exists), then apply a matcap to the **port file**
    (`model` = the port's file under `Hair Ports/`: its game path may be ambiguous
    across options) and screenshot it — the result line ends with the "kept as it is"
    sentence. `POST /actions/hair-port {"remove":true}` must then refuse with "Undo
    matcaps first" while `GET /hair-port` still lists the port; undo the matcap, and
    the remove succeeds. Restore every job. Without a hairstyle Proteus can port to
    your race, this step is **UNVERIFIED**.
  - **G2 horns with a face overlay:** with an Au Ra character, put an asymmetric face
    overlay on and apply a matcap to the horns, in both orders (overlay first, then
    matcap; matcap first, then overlay), then Undo with the overlay still on. After
    each composite, wait with no other action and confirm the overlay is still
    doubled: a fresh `face uv: … -> facelr_…` line in `/log`, no unresolved
    "resolves to our own output … refusing" line, and a face screenshot (not just
    the horns). A non-horn face part must refuse `not-horn`; a face with no horns
    `no-horns`.
  - **G3 (library missing):** apply a library option, then hold the library **off**
    (`/actions/mod-settings`) and screenshot and read `/log`. If more than the
    matcap parts disappear (the whole model, or errors), stop and report: the plan
    re-plans library mode.
  - **G4 (names resolve):** a gear `_mcap…` material must draw; a missing look
    after apply is a Blocker to report, not to work around.
  - **G5 (click preview):** `studio-open` a gear mod with `show:true`, seed `qa-red.png`,
    then `matcap-preview` on gear parts; once `/studio` says `shown`, screenshot (the parts
    are red), check `/state.models` resolves the model outside the mod and hash the mod's
    files (unchanged). Apply red, seed `qa-blue.png`, then preview blue on the now-matcapped
    parts: the screenshot must differ (blue). If a change preview does not visibly update,
    report it (the fix is a redraw for change previews). Preview a library option: no
    collection setting changes (`/actions/mod-settings` read-back). `end` → the mod's own
    look is back. Then Apply blue on the same parts through `/actions/matcap` and screenshot:
    the character shows blue, not red — a stale look after the job's reload is a finding.
    Watch `/log` for any watcher reacting to the preview's `%TEMP%` files.
    A live preview (the brush's, a matcap click preview's, private or shared) is never a
    change of gear or of base (#100, #154): auto refit leaves the previewed slot until the
    preview comes down (Debug "is shown from the Studio's live preview"; Information when
    forced) and starts no job (`/state.autoRefit.busy` still shows `true` for the ~0.75 s
    its walk is due after each push, change or end); a body mod's settings
    change whose only move is the preview logs "(N shown from the live brush preview)" and
    no recomposite. A refit job or a recomposite set off by a preview alone is a finding.
- `needs-confirm` is the panel's confirmation: send `confirmEnable:true` only for a
  library you would switch on by hand, and say what else it turns on (the message
  lists it).
- `studio-busy` means the user has an unsaved Studio edit: never work around it.
- **A matcap on one colour row** (`"row"`, `"sub"`, no `parts`): pick the row with `GET /matcaps` and the
  index map's rows in mind (the Studio picker lists only the rows the index map uses).
  - **Options:** on a real mod whose Single group ships the part's material in each option, preview then Apply a
    row matcap; switch the option through a harness `mod-settings` hold and screenshot both: the matcap is on the same
    row's pixels and each option keeps its own colours elsewhere. `result.row.files` has one file per option.
  - **Undo:** compare the manifest and the model with the job backup's `before`: identical, every `_mcut`/`_mcap`
    redirect gone from every container.
  - **Two-channel normal:** a material whose normal has no blue (a BC5-style export): the part must not vanish off
    the row (screenshot).
  - **Lace:** an alpha-tested or lace material: holes outside the row stay open (screenshot); `rowHoles` is reported
    when holes sit inside the row's triangles.
  - **Undressed variant:** wear a variant the mod doesn't dress (and one whose material the game ships): the row
    matcap and the cut draw there too.
  - **Vertex alpha:** a part without an alpha threshold that carries vertex alpha: the cut triangles look like the
    rest of the part off the row (`cutAlphaSet` true).
  - **Glass** (a characterglass.shpk material, e.g. the Enaretos bracelet's `_b` in `charmed - by solona`): its cut copy is
    moved to character.shpk, so the row's triangles draw solid. Measure inside the pass:
    1. `GET /state` → `materials` shows the glass material's game path resolving to the author's file.
    2. Preview the row → `shown`, `rowGlass` true, `rowGlassTriangles` > 0; screenshots from two angles.
    3. Apply → `applied`, `rowGlass` true; `/state.materials` shows the `…_mcut…` path resolving to its
       `Proteus Matcaps` file while the glass path still resolves to the author's; screenshots from two angles.
    4. A redraw, then a zone change: no crash at load, `/state` and screenshots unchanged.
    5. **Dyed (mandatory):** dye channel 1 through the harness gear route with a stain that changes the dyed rows'
       diffuse; screenshot the converted triangles beside the glass (they must follow the dye). A stain that only
       changes colour-table field 3 shows nothing on either shader.
    6. Undo → `/state.materials` no longer resolves the cut path, the glass path is unchanged, files as before.
- **An overlay row matcap** (a Proteus overlay mod's colour row, not a mod file): it is drawn by the composite, under
  the overlay's Cloth shell, and lives in the overlay's `Proteus/metadata.json` (`SubRowA/B.Matcap`).
  1. Pick an overlay that renders as Cloth on the worn gear (a shell: its row has a sphere map, glow or tile) and an
     ungoverned one (`governed:false`). Seed `qa-gold.png` (`matcap-image`).
  2. `sidecar-edit {"mod","row","sub","matcap":"qa-gold.png"}` → `readBackMatcap`; wait for the composite, then
     `/state.shellMatcaps` names it `drawn` with `cutTexels` > 0. Screenshot the row from two angles: the matcap under
     the print, the overlay's art unchanged elsewhere, holes in the art still open.
  3. Move it to another row (`moved` names the old one) and screenshot; then a skin-only overlay and a print row:
     `not-cloth` / `print-row`, nothing drawn, colours unchanged.
  4. A gear slot full of overlays (no material left): `no-room`, every other overlay drawn as before.
  5. `matcap:""`, then put-back: the shell's look and `/state.shellMatcaps` are as before step 2.

## Idle disk I/O checks

What Proteus reads from the drive while nothing changes, and the routes that drive it.

- **Counters.** `/state.io` is the current window of the idle I/O counters, read without resetting them:
  `discovery calls`, `presence stats` (the 30 s sweep of mod folders), `metadata stats` (one stamp check per Proteus
  mod per discovery), `metadata reads`, `boot probes`, `gear variants runs`, `gear shaders runs`, `body index
  refreshes`, `body index deferred`, `redraws`, `redraw tree reads` (one per redraw). `/log` also gets one Debug line
  `[Proteus] idle I/O, last N s: …` at most once a minute, covering the window that just ended.
- **Boot back-off.** `/state.compositor.boot` is `{latched, step, nextDueInMs}`. With every Proteus overlay mod off,
  `POST /actions/boot-rearm` and watch `/log` for `no Proteus overlay mod enabled … looking again in N s`, then the
  probe at 5 s, 30 s, 60 s, 60 s… — never every 500 ms. A re-arm with a Proteus mod enabled runs a normal boot composite
  (it rewrites Proteus's own output mod, as a zone change does): nothing to put back.
- **Sidecar cache.** `POST /actions/sidecar-edit` with `restoreMtime: true` saves a colour change whose file keeps its
  write time and length; `readBack` must still be the new colour. `/actions/put-back` restores the file while it is
  still what the harness wrote (`sidecar[].result`: `restored`, `unchanged`, `changed`, `failed`), and deletes a
  `metadata.default.json` only when the harness's save created it and it is unchanged (`defaults`). A mod with an unsaved
  user colour edit answers `user-edit-held`: never work around it. A user colour edit made in the few milliseconds
  between that check and the save would be saved first and then saved over (it stays in the editor until its next
  change): do not edit colours by hand during a harness run. Whether a held edit wins over a locked file is
  **covered by unit test only** (`ReadForDiscovery_HeldEditWins_OverIoError`): driving it in game needs an exclusive file
  lock that hitches the framework thread and could let a write land after the hold.
- **Leftover sidecar backups.** A crash with sidecar edits recorded leaves the ledger under
  `test-harness/backups/<session>/sidecar/<mod>/`; the next harness start logs a Warning and lists it in
  `/state.leftoverSidecar` (`fileMatchesHarnessWrite` says whether the file is still the harness's). Nothing is restored
  by itself. To recover by hand: with the harness off, copy that folder's `metadata.json` over
  `<Penumbra mods>/<mod>/Proteus/metadata.json`, then reload the mod in Penumbra.
- **Other collections.** Hold a mod in another collection (`/actions/mod-settings` with `collection`, an id from
  `/state.collections`) and check `/state` `variantRepoint.lastRun.atUtc` and `shaderUpgrade.lastRun.atUtc` do not move;
  the same change in the player's collection moves them.
- **Auto refit off.** `POST /actions/auto-refit {"enabled":false}`, then watch `/state.autoRefit.bodyIndex`
  (`built`, `stale`, `refreshing`, `generation`): mod events mark it stale and nothing lists the mods folders.
  **Do not equip while auto refit is overridden on**: a refit writes into the worn mod, which put-back cannot undo; the
  put-back report lists any such mod in `autoRefit.refitsWhileOverridden` (auto refit's own Undo takes it back).

## Shell output failures (issue sweep D)

What Proteus does when a shell output file cannot be written (#91), and when a published shell is not drawn.
`/state.compositor.recovery` has `writeRetry {lastDecision: clean|retry|give-up, attempt, scheduledRetries60s,
outputIncomplete, timerPending}`, `shellDrawn {lastStep: auto-redraw|notify|notify-redraw-off|silent|defer|confirmed,
autoRedraws5m, autoRedrawKeySet, noticeKeySet, checksInFlight}`, `shellFault {armed, shell, slot, until, withheld,
lastHeal: healed|gave-up}` and `moveFault {patterns, movesLeft}`.

- **Not exercised is never a pass.** A step whose fault or lock was not confirmed taken — no `shellFault.withheld`, no
  "PARTLY drawn" Warning or Penumbra `FailedSubResource` in `/log`, no "was locked; written after" or "output write
  failed" line — is reported **not exercised**, never a pass.
- **Automatic redraws are limited to 2 per 5 minutes** (`/state.compositor.recovery.shellDrawn.autoRedraws5m`). Do not
  repeat the redraw steps within 5 minutes: a 3rd run goes straight to the message, which is the rate limit, not a defect.
- Keep the auto writers off. Toggle the **shell's own Proteus mod** (the one whose layer is on the host — for the Iris
  layer on a0053/rir that is "DT ButterflyEffect Proteus", not the dress mod "Iris - by Solona") with
  `/actions/mod-settings`, so the shell's materials reload; an unrelated mod's toggle may never re-request them.
- **With auto redraw off, ambient triggers do nothing**: temporary `mod-settings` holds and `boot-rearm` answer
  "Recomposite skipped … auto redraw is off". Drive a composite with a permanent `mod-settings` change
  (`"permanent":true`), which forces one, or `shell-fault {"clear":true}`.
- **Write retry:** `output-lock {"files":["textures/ss_*_*.tex"],"failMoves":2}`, toggle → `/log` "was locked; written
  after 2 retr(ies)", no `Failed to write`, `moveFault` null after.
- **Latch:** `failMoves: 6`, toggle → "output write failed … retrying in 1500ms (attempt 1/3)", then
  `writeRetry.lastDecision: clean`; never "skipped — inputs unchanged" while `outputIncomplete` is true. A write
  makes 6 move attempts before it fails, so `failMoves` below 6 is absorbed inside one write (models included); and
  a model is moved only when its bytes changed, so change that host's layers before each attempt.
- **Glasses carrier on a failed facewear write:** `output-lock {"files":["models/secondskin_0_*.mdl"],"failMoves":6}`
  (the facewear host is host 0; shell output is content-addressed, `secondskin_{h}_{hash}.mdl`), toggle a
  facewear-host layer → "removed our injected glasses … could not be written"; `/state.models` never shows e5521
  `_met` resolving to the game's own file.
- **Give-up without a loop:** `output-lock {"files":["textures/ss_1_*.tex"],"failMoves":24}` (one letter: a failed write
  costs 6 moves and a give-up 4 failed writes; use the `ss_{letter}_*.tex` of the layer under test), then toggle the
  mod whose layer has that letter, or nothing matching is written → three retries, a Warning and one chat line naming
  the accessory; `/state.redraws.count` stops rising. Release, toggle, recovered. An `ms` hold no longer works here:
  it holds existing files, and a changed shell writes a new name.
- **Stale shell model (2026-11-29):** after a host shift — through the **Neck** slot only (`/actions/equip` a necklace
  so host index 1 changes owner; never RFinger/LFinger, whose a0053 is the Emperor's carrier: 409 `carrier-slot`) —
  every shell host's `/state.models` `Loaded` equals the manifest's file for its game path and carries `_{16 hex}`, and
  `/log` has no Penumbra "Failed to asynchronously load" for a host material.
- **Redraw heals it:** `shell-fault {"shell":"any","until":"auto-redraw"}`, toggle, confirm the fault took, then
  "redrawing the character once", `shellFault.lastHeal: healed`, "second skin is drawn", no chat, `lastStep: confirmed`.
- **Named message:** `until:"put-back"` → one automatic redraw, then exactly one chat line naming the accessory; a
  further toggle gives no second redraw and no second line.
- **Auto redraw off:** `auto-redraw {"enabled":false}` → no automatic redraw and the "Auto redraw is off" message; no
  retry timer and `scheduledRetries60s` unchanged.

## Copy Logs (the exported zip)

Write a line `copylogs` to `%TEMP%\proteus-dev-command.txt`: it runs the Settings tab's Copy
Logs, full refresh included. `/log` says `copylogs: saved` when `Proteus-log-<stamp>.zip` is on
the Desktop; asked for twice, it is one export. Keep what you extract in your scratchpad and
delete the zips you made.

- **Texts:** search `proteus-log.txt` and `settings.txt` for the character's and every
  collection's name, and for design names: none may be there (lines an older build logged within
  the hour before can still name designs). The `same window` part holds only Proteus,
  Penumbra's warnings and errors and Dalamud's loader: the rest can name other players. The Debug line `Copy Logs: settings read` gives the
  framework-thread time.
- **Picture:** with chat, name plates, the party list, a target and a Proteus window showing,
  `screenshot.png` has none of them. Repeat in GPose, with an NPC dialogue open, and with another
  plugin's overlay on. Any of the HUD left in it is a blocker.
- **The HUD is back:** take `/screenshot?ui=false` straight after. Repeat with the HUD already
  hidden (it stays hidden), the game minimised (no picture, the log's header says why, the HUD
  untouched), a low frame rate, and the plugin unloaded mid-export.

## Poses and the camera

For fit checks from behind and in a bent pose (knee standoff). Other players see an
emote: keep it to what the check needs.

- `POST /actions/emote {"emote":"groundsit"}` (or `sit`; nothing else) sits the
  character; the answer comes after ~3 s with `settled: true` once `mode` is the loop.
  One emote every 3 s; refused while sitting down or standing up (`emote-settling`),
  when already in an emote loop (`emote-busy`: put back first), and in combat, duty,
  mounted, casting, occupied or a cutscene (`emote-blocked:<condition>`).
- `POST /actions/camera {"yaw":180}` turns the camera to look at the back (90 / -90:
  the sides; `pitch` and `distance` too, clamped and listed in `clamped`). The game's
  auto-adjusting camera options may move it again later: a put-back then reports
  `changed` and leaves it.
- Recipe for a back/side screenshot: `emote` (or not), `camera {"yaw":180}`, wait for
  the answer, `/screenshot`, `camera {"yaw":90}`, `/screenshot`, then `put-back`.
- While an emote or camera change settles, or a put-back confirms, other changes
  answer 409 `busy` ("a pose change is still settling; wait for its answer"); reads and
  `posedump` still answer.
- HTTP `put-back` stands the character up (the emote played again) and puts the camera
  back while they are still what the harness left, then confirms ~4 s later:
  `pose.emote` `stood` / `failed` / `changed` / `none`, `pose.camera` `restored` /
  `changed` / `none`. A `failed` stand-up stays recorded: read `/state.pose` again after
  5 s, and put back again if still seated. `stand-requested` is only ever seen in the
  log after a stop on the framework thread (`off`), never in an HTTP answer; a stop off
  it (an unload) sends nothing and logs `emote:<name>` and `camera` as left.
- `POST /actions/posedump {"label":"idle"}` writes the live pose and drawn models under
  the harness data folder (`posedumps/<session>/<label>/`), with `harness.json` beside it saying what the character
  was doing (emote, mode, camera): check it before using a dump as a sit (Windows device names such as `con` are
  refused as labels). `/state.pose.emote` names an emote only while seated. The harness never deletes
  them: delete them by hand when done. They list your mod files:
  never quote a posedump path in a report, issue or commit.

## Waiting for the game

- **Gear shader upgrade — it WRITES INTO THE WORN MODS.** `/state` `shaderUpgrade` is
  `{enabled, busy, waiting: none|penumbra, awaitingRedraw, maskGloss,
  upgraded:[{gamePath, modDir, file, form: index-mask|diffuse}],
  left:[{gamePath, source, reason: old-table|unsupported-form|unreadable|compositor|write-failed|legacy-mod|mixed-specular|specular-from-other-mod|unsupported-placement|proteus-pack|declined|row-matcap}],
  masks:{memoHits, decodes}, lastRun:{kind: upgrade|undo-worn|upgrade-now, modsChanged, filesChanged, restored, kept, refused, reloaded, redrawRequested, atUtc, message}, lastUndo: the same shape}`
  (`message`: an undo's refusals, mod-relative paths only, scrubbed; `lastUndo`: the last undo-worn run, kept through the
  automatic walks after it — read the undo's outcome there, since its own redraw's walk replaces `lastRun` — and cleared by
  upgradeWornNow; `row-matcap`: a row matcap was cut from the file's
  earlier upgrade, so a changed file is left alone under it).
  After switching it on or equipping, wait for `shaderUpgrade.busy == false` before you assert. **Clean up everything
  you caused:** hash every file of each mod you will touch first; afterwards undo every row matcap you added on an
  upgraded piece FIRST (the upgrade's undo refuses — counted in `lastRun.refused`, said in `lastRun.message` — any file a
  row matcap was cut from), then, while wearing each upgraded piece, POST
  `{"enabled":false,"undoWorn":true,"decline":false}` — switching the setting off in the SAME body, or the undo's own
  redraw walks and upgrades the pieces again — and check every non-manifest file hashes as before, the mod's redirects
  are as before, and no `Shader Upgrade/` folder, `Proteus/shaderupgrade.json` or `Proteus/shaderupgrade-backup/`
  remains, and that `lastRun.refused == 0`. This undo deletes the gear shader upgrade's OWN backups as it restores them: that is the feature's undo, not
  the harness's refit backups, which ADR 0002 says the harness never deletes. `upgraded[].mask` names the Form B mask
  (`{gamePath, file}`).
- **Necklaces and bracelets — it WRITES INTO THE WORN CHEST PIECE'S MANIFEST.** `/state` `showAccessories` is
  `{enabled, busy, waiting, awaitingLoad:[slot], shown:[{modDir, item, necklace, bracelets}],
  left:[{modDir, item, slot: nek|wrs, reason: author-hides|author-choice|other-mod|game-item|meta-unreadable|game-table-unreadable|legacy-mod|proteus-pack|unclear-options|declined|changed-since|record-unreadable|write-failed}],
  stillHidden:[{slot, by: gloves|hat}],
  lastRun:{kind: repoint|show-worn-now|undo-worn, modsChanged, entriesWritten, removed, kept, refused, reloaded, reveal: none|in-place|redraw, entrySeen, rehost: none|running|done|timed-out, nothingRecorded, atUtc, message}}`.
  It sets EQP Body bits 0x0800 (necklace) and 0x1000 (bracelets) in the mod's own entries. **It is ON by default**, so a
  worn piece may already be edited. Copy the mod's `meta.json` first. An automatic run must never raise `redraws.count`:
  at most one in-place reload, and whether that loads a skipped accessory is an open question to record (`awaitingLoad`
  empties on the next walk if it did). `lastRun` keeps the last run that changed something or that a button started: an
  automatic walk that changed nothing does not replace it, so go by `atUtc`. Its `reveal` is the whole walk's, so a
  `redraw` on a `repoint` run is another stage's. After an undo with an overlay hosted on `nek` or `wrs`, wait for
  `rehost` to leave `running`. **Clean up:** while wearing the piece POST `{"enabled":false}`, then `{"undoWorn":true,"decline":false}`, check
  `meta.json` is as before and no `Proteus/showaccessories.json` remains, then put the switch back as you found it.
- **Gear variants — it WRITES INTO THE WORN MODS' MANIFESTS.** `/state` `variantRepoint` is
  `{enabled, busy, waiting: none|penumbra, awaitingRedraw,
  worn:[{modDir|null, item: "e6255 Body", variant, effectiveMaterialId, loadedFolder: "v0001"|null}],
  repointed:[{modDir, item, materialId, folders:[int], variants:[int], legacyImcVariants:[int]}],
  left:[{modDir, item, reason: several-variants|mod-imc|other-mod-material|no-imc|meta-unreadable|outranked|legacy-mod|proteus-pack|declined|write-failed}],
  lastRun:{kind: repoint|repoint-now|undo-worn, modsChanged, foldersWritten, removed, kept, refused, reloaded, redrawRequested, nothingRecorded, atUtc}}`.
  It writes NO Imc entries: it copies the mod's own `…/v{N}/<name>` material redirects to `…/v{M}/<name>` (same file)
  inside the same options and containers, appended after their existing keys. `legacyImcVariants` lists Imc entries an
  older build (1428) wrote; they are still undone.
  `loadedFolder` is the material folder the game actually loaded for the piece (from the resource map), the real-game
  cross-check of `effectiveMaterialId`. **It is ON by default**, so it may already have written into a worn mod before
  you start: to take a "before" reading, first POST `{"enabled":false,"undoWorn":true,"decline":false}` while wearing
  the piece, check `repointed` is empty and wait for a redraw. After switching it on or equipping, wait for
  `variantRepoint.busy == false` and a redraw before you assert. **Clean up everything you caused:** copy the mod's
  `meta.json` and hash its other files first; afterwards, while wearing each repointed piece, POST
  `{"enabled":false,"undoWorn":true,"decline":false}`, check the manifest is as before (every container's `Files`,
  `DefaultData.Manipulations`) and no `Proteus/variantrepoint.json` remains (unless a case repointed a copy by hand: undo keeps such released keys recorded), then switch it back on (`{"enabled":true}`, the user's default) unless the user
  had it off.
  **Case A (a game-served variant, e.g. Satin - Sleepwear's e0050 Body, which ships only `v0003`, worn as the
  Coliseum Shawl, variant 1):** take the "before" reading as above (`loadedFolder` `v0001`, the game's material on
  the mod's model), then switch it on and check `repointed` lists folder 1, each container holding
  `.../v0003/mt_c0201e0050_top_a.mtrl` gained `.../v0001/...` -> the same file appended after its keys, no Imc
  manipulation was added, and the v0001 material now resolves into the mod.
  **Case B (custom-named material shipped only under `v0001`, e.g. Elegy - Clara Lingerie's e0051 `_top_b`, worn as the
  Striped Summer Top, variant 2):** take the "before" reading as above — wear the piece and record `loadedFolder` and a
  screenshot with the feature off and nothing repointed. If `loadedFolder` is already `v0001` (the game fell back for
  the missing material), STOP and report it as a finding: "wrong" must narrow to "a vanilla file exists under the worn
  folder" and EDGE-imc-all-variants-33 flips. Otherwise switch it on and check `repointed` lists the worn folder in
  `folders`, the worn `v{M}` material now resolves into the mod (`loadedFolder` stays `v{M}`, its file the mod's), and the
  piece is drawn.
  **Case C (a competing model replacement, EDGE-imc-all-variants-41):** "moonfire lace - by solona" (e0317 Body, ships
  only `v0001`) worn as variant 2 with Rose, Sweetheart Lingerie and Equinox enabled (each also replaces the e0317 model
  and ships its own `v0002` material). With the "before" reading taken as above (`loadedFolder` `v0002`, Rose's
  material on moonfire lace's model), switch it on: `left` no longer lists it as `other-mod-material`, `repointed`
  names it with `folders` [2], every moonfire lace container holding `…/v0001/mt_c0201e0317_top_b.mtrl` gained
  `…/v0002/…` → the same file, no Imc manipulation was added, and the v0002 material now resolves into moonfire lace
  (`loadedFolder` stays `v0002`).
- After a refit or restore, wait for the job to end, then for `/state`
  `autoRefit.busy == false` and `compositor.phase == "idle"` before you assert
  anything or take a screenshot.
- `redrawRequested` only says a redraw was asked for; `redrawObserved` says one
  arrived; `redraws.count` in `/state` counts them.
- `autoRefitFollowed: true` means auto refit woke up after the redraw — and may have
  written into worn mods, including this one. **Prefer testing on mods the
  character is not wearing**, and expect a worn mod to be refitted again after a
  restore.
- Known limitation: a refit cancelled before its worker started reloads nothing (it
  wrote nothing).
- **Hair ports — the plugin's own hair path writes too.** `/state` `hairPort` is `{autoFit, earless, busy,
  worn:{gamePath, modDir, ported, portsInMod, busy, message, failed, earless, warning},
  check:{running, owed, done, total, race, message, rows:[{id, modDir, targetGamePath, state}], lastFitted}}`. After
  any hair-port, hair-remove, refit or restore job, the job's reload makes Penumbra report the mod edited, and the hair
  watcher owes a check of that mod (`check.owed`) about 400 ms later; the redraw also makes it look at the worn
  hairstyle. Either may add ports of the player's own race (`ports[].auto == true` in `GET /hair-port`) when the mod
  is on in the player's collection and "Fit hair automatically" is on — even right after a restore. So: wait for
  `check.running == false` and `worn.busy == false` (and `check.owed == false` where it clears), `GET /hair-port`
  again, and tell `"auto": true` ports (the plugin's) from yours (`"auto": false`) before you assert; restore even
  while a check is owed, then look for `auto` ports again. **Prefer mods that are off in the player's collection** for
  file-level checks, and hairstyles the character is not wearing.
- **What a hair-port QA run cannot verify** — say so as UNVERIFIED for the user: that the automatic path never
  starts a port across the sexes, remakes a Studio port after an author update, or leaves an undone one alone (they
  need the character, the author's files or Settings); and anything visual of a race or sex the character is not (a
  screenshot shows the character only). Check files, the record and the rows through the routes; screenshot only a
  port of the character's own race while they wear that hairstyle.
- **What restore does not cover for hair:** the hair watcher's session memory (its refusal memo and remembered
  warnings), and ports the automatic path makes after the restore's reload.

## Personal data

- `/log` scrubs the Windows user name and every collection and character name seen
  this session, as whole words. Penumbra's built-in `Default` collection is not
  scrubbed, names under 3 characters are not, and **other players' names are not**.
  A collection named like a body key or a common word (`Rue`) masks that word in
  the log too.
- **Screenshots show the game HUD, chat, party lists and name plates** even with
  `ui=false` (that only hides Dalamud's UI).
- Keep screenshots and log excerpts in your **scratchpad only**. Never put names,
  log excerpts with names, or screenshots into commits, tasks, issues, memory or
  reports; describe what they showed in words.

## Keep the new body's pubes (refit-keep-pubes)

- Rue+ ships its pubic hair `_bibopube.mtrl` only through its per-race "Pubes - …" groups, whose "Off" option has no
  files; its crotch mesh `_betterpube.mtrl` is in Required Files. Whether a refit carrying `_bibopube` still draws with
  that group Off is unmeasured. First, with the owner's Rue+ "Pubes" group set Off in Penumbra and the legs slot empty,
  check that Rue+'s own bare legs (`c0201e0000_dwn.mdl`, which name `_bibopube` themselves) still draw. Then, with the
  group still Off, `POST /actions/refit {"mod":"<a Bibo+ legs garment>","bodies":["rue"],"pubes":true}`, equip a made
  Rue+ size and confirm the legs draw. To set the group Off for the check only, hold Rue+ with
  `/actions/mod-settings` `"options"` (see **Checking other sizes**).

## The ears' switch of hair ports

The character must be a Miqo'te woman with hairstyle 118 and no hat: only the owner can change race, so ask, and ask
before changing her hair (others may see her). Nothing shows on another race.

1. Build the pack: `dotnet test … --filter "FullyQualifiedName~HairEarsSwitchPackLocalTests"` prints its `.pmp`. Install it
   with `install-mod`.
2. **Drawing.** Hold it on with a high priority, then with `"options":{"Miqo'te ears":["Off"]}`, then `["On"]`: a
   screenshot each. Only the ears come and go. All hair gone means a material did not load, not the switch.
3. **Removal.** Put back. Hold it on at a low priority, so her look stays; then the same with `"permanent":true` (refused
   before the hold: discovery lists only mods with settings). Check the collection file: `Before` 1, `Miqo'te ears` 0.
   `hair-port` with `"remove":true` on `c0201h0118`: the job must end `done` with `reloaded: true`, the group still there on
   `atrx_proteus_ears_none`, `Before` still 1, no `[ERR]` in `/log`. **Deleting the group instead fails the reload**
   (Penumbra's `CollectionStorage.OnModPathChange` throws), which is why it is never deleted.
4. Port both again (`"both":["c0801"]`): `switch.mayBeOff` is true and the group is the same one.
5. Never restore a `both` job's backup from before the mod had the group while the mod has saved settings: that takes the
   group away too, and the reload fails the same way.
6. `put-back`, then `restore` the removal's job. The pack stays installed: name it to the owner to delete.
