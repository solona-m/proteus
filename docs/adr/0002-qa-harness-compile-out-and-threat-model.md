# ADR 0002: The QA test harness is compiled out of every CI build, and is loopback + token only

## Status

Accepted

## Context

Adversarial QA (the ai-workflow `adversarial-qa` agent) drives a feature through
whatever surface it exposes, with Bash and curl. Proteus has no such surface: it
runs inside the game, and until now every in-game check was the user's
("UNVERIFIED"). The QA test harness (`Proteus/TestHarness/`, guide in
`docs/agent-rules/adversarial-qa.md`) gives QA one — a small HTTP API inside the
plugin that reads state, logs and the screen, and can refit and restore a mod,
and for the session equip gear on the character and hold mod settings.

That is a local control port inside a game client, able to write into users'
Penumbra mods. It must never reach a user, and while it runs on the developer's
machine it must not be reachable by anything but the QA agent.

The release workflows build with exactly the canonical local command,
`dotnet build Proteus/Proteus.csproj -c Release` (AGENTS.md Rule 1), so neither
the configuration nor a command-line flag can tell a release build from a local
one.

## Decision

**Compiled out, decided by the CI environment.** `Directory.Build.props` sets the
MSBuild property `ProteusTestHarness` to true, then forces it false when `CI` or
`GITHUB_ACTIONS` is `true` (GitHub Actions sets both). It drives the
`PROTEUS_TEST_HARNESS` define and `Compile Remove="TestHarness\**"` in
`Proteus.csproj` and `Proteus.Tests.csproj`. Every CI build — stable and testing
releases, CI tests, CodeQL — leaves the harness out. The build prints
`Proteus test harness: compiled IN|OUT`.

**Checked on the artifact.** Both release workflows fail before the release step
if `Proteus.dll`, loose or inside `latest.zip`, contains the string
`Proteus.TestHarness`, or if the zip has no `Proteus.dll`. For a testing release
this is the only gate (`test.yml` runs for `main` only). `HarnessReleaseGuardTests`
pins the step; `HarnessBuildFlagTests` asserts no harness types whenever `CI` or
`GITHUB_ACTIONS` is set at test time, and is the local check that a build copied
to the game has it.

**Off until the user turns it on.** A dev-loaded build only (`IsDev`), started by
the user typing `/proteus harness on` — never from the dev-command file. An
autostart marker keeps it on across a rebuild-and-reload until `off`.

**Threat model.** IPv4 loopback socket only (`TcpListener(IPAddress.Loopback, 0)`,
never `HttpListener`'s host routing); a fresh 32-byte token per session, accepted
only as `Authorization: Bearer`, compared in constant time, never logged; any
`Origin` header refused (browser CSRF); `Host` must be `127.0.0.1:<port>` or
`localhost:<port>` (DNS rebinding); no CORS headers; hard limits on headers, body,
time and connections. The token keeps out browsers, other users and remote hosts.
A process running as the same Windows user can read the session file and is out
of scope — it could equally edit the mods directly.

**Writes are undoable.** Every refit backs the mod up first; every restore
snapshots the mod as it is before writing; the harness never deletes or
overwrites a backup.

*Amended 2026-11-05:* equips (through Glamourer, no lock) and mod holds are
recorded per session and put back on request, on `off` and on unload. Holds are
Penumbra temporary settings under the harness's own key, never saved to a
collection. A stop off the framework thread cannot put back, and logs what it left.

*Amended 2026-11-06:* the harness can also apply a Glamourer design (Glamourer's own
`ApplyDesign` IPC, created inside the harness, never in `Interop/`), edit or clear a
live design-binding colour override, and write a Proteus mod's permanent
enabled/priority. A design apply's restore can write any mod's own settings (with
"Restore every mod on the character" on, other mods' too): every mod whose own
setting changed is recorded and put back, options included, and back to inheriting
when it had no setting of its own. Other plugins' temporary settings a restore clears
are not put back (their owner re-asserts them). All of it is put back with the same
"still what the harness left" checks, Glamourer state first; the permanent settings and the live binding state go
back only once the Glamourer state has (otherwise `skipped-inconsistent`). Their
durability class differs from a refit's: the undo is held in memory, and before the
session's first change that outlives the game the Before values are written to
`test-harness/backups/<session>/binding.json` for recovery by hand, with no replay.
The harness never writes the binding store or a mod's files on this path. The
release guard checks a second marker, `HarnessSuppressApplySignals`, a member of the
harness-only `DesignBindingService` partial.
It can also drive the Studio: its routes (`/studio`, `studio-open`, `studio-set`,
`studio-drag`) drive the Studio panel through its own controls' code, and a drag
writes into a mod through the Studio's brush save. They open only a mod with no
saved Studio edits, never flush the user's edit, and keep one session at a time.
At put-back the harness restores the model files and deletes the
`meshvolume-backup` (and `meshvolume.json` record) its own saves created, through
the Studio's "Undo saved changes" — an exception to "never deletes a backup" — but
only when every file the record lists was written by a harness save and still
hashes as the harness last wrote it, and the model is untouched in the Studio;
otherwise it leaves everything and reports `changed`. The panel's settings, locks
and open model are restored. The panel's harness code is a partial compiled out
with the rest.
It can also drive the Studio's Matcaps tool (`/matcaps`, `matcap-image`, `matcap`).
A matcap job writes into a mod through the panel's own entry points, after a
whole-mod backup like a refit's, and refuses while the user has a Studio edit
pending (it never flushes it). Three things are new on this path: it writes a
**third-party** library mod's permanent option and enabled state in the player's
collection — the Before is written to the session record first, and put-back
restores it only while it is still what the harness left (the binding ledger's
rule); it writes and later deletes test images of its own (`qa-*.png`) in the
global matcap folder, leaving any one changed since; and matcap Undo and Forget
delete or retire the `matcap-backup` files they restore from or no longer need — a
second, narrow exception to "never deletes a backup", backed by the job's
whole-mod backup. `GET /matcaps` also starts (and with `retry=1` re-arms) the
download of Proteus's own matcaps into the plugin's config directory — the same
first-use download the pane makes; it writes no mod and no setting, so there is
nothing to put back.

**Amendment (2026-11-07, matcap click preview).** `matcap-preview` runs the Matcaps
pane's thumbnail click on the Studio session's model: it switches the tool, ticks
parts and asks for the preview. It writes no mod and no collection setting; what it
puts on is a Penumbra temporary mod on the player's collection (the live brush's own,
one at a time) redirecting the model and its new materials and textures to private
files in `%TEMP%`, a library option's texture as a copy rather than the library's
file. Put-back ends it with the Studio session, as do the panel's own end paths, and
the files are swept at the next load after a crash. The matcap job's separate change
form (`entry`) is gone: Apply on parts that already have a matcap changes it, as the
pane's Apply does.

**Amendment (2026-11-07, idle disk I/O checks).** Four more abilities, so QA can
check what Proteus reads from the drive while nothing changes:
- `boot-rearm` re-arms the compositor's boot probe as a zone change does. It writes
  nothing of its own; with a Proteus mod enabled the probe runs a normal boot
  composite, which rewrites only Proteus's own output mod.
- `sidecar-edit` writes one colour row of a Proteus mod's own sidecar
  (`Proteus/metadata.json`) through Proteus's own save. It backs the file up and
  writes a ledger (`backups/<session>/sidecar/<mod>/`) before the first save, refuses
  a mod with an unsaved user edit, and holds one lock across the edit and each
  restore. Put-back (on or off the framework thread) restores the file only while
  it still hashes as the harness wrote it, and deletes a `metadata.default.json`
  only when the harness's save created it, it is unchanged and the file was
  restored — a third narrow exception to "never deletes". A crash leaves the ledger:
  the next start reports it and restores nothing by itself.
- `mod-settings` takes another collection: still a Penumbra temporary hold under the
  harness key, never saved; put-back's sweep covers every collection Penumbra lists.
  `/state` lists collection ids only, never names.
- 2026-11-25: `mod-settings` takes `options`, selecting a mod's options for the same
  temporary hold: never saved, never with `permanent`; put-back removes it whole. The
  answer, `/state.harnessChanges.holds[].options` and the refusals carry the mod's
  group and option names, scrubbed of session names; the hold's log line carries them
  too (the same class of data as the mod folder names already logged).
- 2026-11-25 (knee standoff): `emote`, `camera` and `posedump`. `emote` is the first
  harness route whose effect leaves the client: other players see the character sit.
  It plays only an allowlisted looping emote (`sit`, `groundsit`, by pinned Emote-sheet
  rows checked at the first call; a mismatch refuses every emote), at most one every
  3 s, and refuses in combat, bound by duty, mounted, casting, occupied, in a cutscene,
  an emote the player started, an unavailable emote and one still settling. `camera`
  orbits the active camera (yaw, pitch, distance, clamped to the game's limits), held
  in memory only; `posedump` writes the live pose and drawn models under
  `test-harness/posedumps/<session>/<label>/`, at most one every 5 s (each dump writes
  several MB on the framework thread: a frame hitch), never logs its folder, and is
  never deleted by the harness. Threading: no framework-thread wait; every settle is one
  hop, one off-thread wait, one hop, with a busy gate (`PoseSettling`) refusing emote,
  camera, equip, hold, design apply and put-back meanwhile. Put-back stays one hop: the
  stand-up (the emote played again) and the camera's Before are sent there only while
  still what the harness left, and confirmed on one later hop; a stop on the framework
  thread sends them unconfirmed (`stand-requested`); a stop off it posts nothing and
  logs `emote:<name>` and `camera` as left. All of it compiled out of CI.
- `auto-refit` switches auto refit for the session in memory only. It is never
  written to the configuration, so no save can keep it; put-back or unload clears
  it, and put-back lists any mod a refit wrote into while it stood (those writes are
  not undone by the harness).
  *(2026-11-18, refit-keep-pubes.)* Its `pubes` field overrides "Keep my body's pubes
  on refitted gear" the same way: memory only, never saved, cleared by put-back or
  unload whether or not `enabled` was ever sent, and refits made while either override
  stood are listed alike. `refit`'s `pubes` overrides the size set's box for one run,
  as `keepHiddenSkin` does.

**Amendment (2026-11-08, shell output failures).** Three more abilities, so QA can
drive issue sweep D's recovery flows on demand:
- `output-lock` either holds read-only handles (no write or delete sharing) on up
  to 32 existing files of Proteus's **own** output mod for at most 120 s, or makes
  the next N (at most 60 — raised from 20 when shell output became content-addressed
  and a give-up could only be driven this way) moves of matching output files fail
  in memory. It writes
  nothing; handles die with the process and are released at expiry, on release, at
  put-back, on `off` and on unload.
- `shell-fault` leaves one shell texture redirect out of Proteus's **own** manifest
  at publish. Healed before Proteus's automatic redraw (rebuilt from the live
  manifest with its manipulations kept, recorded as a publish) or cleared by
  put-back or `off` with a recomposite (an unload clears it without one); a crash loses it with the process
  and the next composite publishes in full.
- `auto-redraw` switches the compositor's auto redraw for the session in memory
  only, never written to the configuration; put-back or unload clears it.

**Amendment (2026-11-17, matcap on one colour row).** The `matcap` job (and the
`matcap-preview` click preview) take `row`, `sub` and `material`. A row Apply writes
the matcap as before and, new on this path, cut copies of the part's own material
with a redirect **inside each author option or Combining container that redirects
that material** (plus default data and the worn folder's containers by the same
per-folder rule the panel uses). Nothing else changes: the job still takes its
whole-mod backup first and put-back restores it byte for byte, the preview still
writes no mod (a temporary Penumbra mod, cut copies at the cut's own paths only),
and the whole harness stays compiled out of every CI build.

**Amendment (2026-11-18, refit one worn mod now).** `auto-refit` also takes
`{"refitWornNow":true,"mod":"<folder>"}`: "Refit what I'm wearing now" for the pieces
worn from that **one** mod (the folder resolved through Penumbra's own list, so a
path never reaches the disk), so QA can check the split-waist seam fix in game. This
changes the 2026-11-07 statement above that auto refit is never written to the
configuration, in one bounded way:
- Refused unless auto refit can run now (on, a preferred body, nothing working), so
  nothing is ever left armed; the walk's "refit everything" is never set, and pieces
  of every other mod are never enqueued.
- Before anything starts, the mod's collection setting is recorded in the binding
  ledger (as the matcap job's library setting is) and the collection's auto refit
  preference (`AutoRefitByCollection`) is recorded in memory and in the session's
  record folder; a record that cannot be written refuses the request.
- The job backs the whole mod up first; restore by job puts its files back (files
  only, as every job's restore). Put-back restores the setting and the preference
  only while each is still what the job left — one the player changed meanwhile is
  theirs — and the preference's restore is the harness's one `Configuration` write.
  While auto refit is working the preference waits for the next put-back; a job that
  timed out leaves it as it is and says so.
- Compiled out of every CI build like the rest of the harness.

**Amendment (2026-11-18, row matcaps on glass).** `equip` takes optional `dyes`
(two Glamourer stain ids), so QA can check a dyed part: the stains are recorded with
the slot for the session and put-back restores the slot's original item and dyes, as
for any equip. `/state` gains read-only `materials` (gear material game paths and the
files Penumbra resolves them to, scrubbed like `models`). A glass part's row cut is
written by the same `matcap` job and backup as before.

**Amendment (2026-11-25, install a local mod pack).** `install-mod` asks Penumbra to
install a local `.pmp` with Penumbra's own importer (`Penumbra.InstallMod.V5`, a
harness-only gate created in `GameHarnessAdapter`, docs/ipc-contract.md §6 H3; never
in the shipped bridge or `IpcContract.Entries`), so QA can try a mod the owner has as
a file but not installed (the owner allowed it, plan genital-switches). The threat: a
local caller with the token can add a mod to the owner's Penumbra. Mitigations: the
token; local builds only, compiled out of every CI build like the rest of the harness;
the path must be an existing absolute `.pmp` with a `meta.json` `Name`; a mod of that
name already listed is reused (409 `exists`), never installed twice; the new folder is
found by that name in Penumbra's list, never by count alone; Proteus itself writes and
deletes nothing under the mod root. The installed mod stays: it is never put back.

**Amendment (2026-12-13, save ticked parts as an accessory).** `studio-accessory` presses
the Studio's "Save the selected parts to an accessory mod" on the harness session's model
(plan parts-accessory): Proteus writes a NEW slotless accessory mod (a content pack) into
the mod root through its own writer — staged, manifest last, moved into place — and
registers it with Penumbra's existing AddMod, the same call a refit mod is made with (no
new IPC). The threat: a local caller with the token can add mods to the owner's Penumbra.
Mitigations: the token; local builds only, compiled out of every CI build; only on a model
the harness opened (`studio-open`), refused while a Studio edit is unsaved; the source mod
is never written; the new folder is always a fresh name (`… (2)` on a clash, never an
existing folder); nothing of the user's is touched, so nothing needs putting back. Like
install-mod's, the new mod is kept and never put back — the harness deletes nothing — but
unlike a Studio save it is filed and left switched off, so the player's collection is never
changed for good; QA wears it only through the existing temporary hold (`mod-settings`),
which put-back drops. Keeping it was decided in auto mode under the owner's standing
authorization, not asked of the owner. The
job answers its folder and every authored file with its SHA-256, mod-relative, so QA can
check it is untouched before removing it by hand.

**Amendment (2026-11-25, studio freeze).** The Studio holds the player character still
while a brush or Move/Rotate/Scale works on it (`CharacterFreeze`, which sets the
player's own action-timeline slot speeds to 0 and writes back each held slot still at
0 on release). For QA:
- `GET /studio` gains a read-only `freeze` block: the effective setting and the
  harness override, the state (`off`, `idle`, `unavailable`, `no-character`, `gpose`,
  `busy`, `settling`, `frozen`), `busyReason`, the slot speeds and the held slots, the
  timelines learned as idle, the write/restore counters, the four timeline arrays and
  a pose sample of `j_kosi`, `j_sebo_b` and `j_kao`.
- `studio-set` takes `tool: inflate | deflate | navigate` besides move/rotate/scale (a
  lock under any of them is refused `wrong-tool`, never mapped to Move), and
  `freeze: true | false`: a **memory-only** override of the user's setting for the
  session, never saved. It is recorded with its Before, listed among what is left,
  and cleared inside the memory-only output put-back — so by put-back with or without
  a Studio session, on `off`, on unload and in the off-thread stop; the put-back
  answer's `output.freeze` says `cleared` or `none`. `EndSession` clears it too.
- The freeze itself is client-side, writes nothing persistent, and lapses by itself
  250 ms (and 3 framework updates) after the Studio stops asking.
- Compiled out of every CI build like the rest of the harness.

**Amendment (2026-12-01, earring hosts: empty a slot).** `equip` takes
`{"slot":…,"nothing":true}` on any of the ten gear slots: it equips Glamourer's Nothing
(item 0) for the session, through the same gate, carrier-slot 409 and record as any
equip, so QA can watch Proteus put its invisible carrier into an empty slot (the
earring carrier). `nothing` must be the literal `true` and comes alone (no item, model
or dyes). Put-back restores the slot's original as for any equip, with one narrowed
exception for these records only, on the slot the record emptied: the slot still counts
as the harness's when it is empty or holds the carrier Proteus **recorded** in that very
slot, by the item id of the same Glamourer read (a carrier slot alone never counts, so a piece the
player put on since is reported `changed` and left). The original is then put back over
Proteus's carrier, or nothing is written when the original was itself empty. While such
a record exists, the `put-back` route answers 409 `busy` until the compositor is idle and
no carrier re-ask is pending, so a carrier cannot land over the restored piece; the
`off`/unload put-back is never refused. No new threat class: emptying a slot gives what
equipping an Emperor's New piece already could, session-scoped and undone by put-back,
`off` and unload. Compiled out of every CI build like the rest of the harness.

**Amendment (2026-12-01, worn-refit undo).** `POST /actions/auto-refit {"refitWornUndo":true,
"mod":…}` runs auto refit's own "Undo for what I'm wearing" for the pieces worn from ONE mod
(#122), so QA can check an Undo after a forced remake. Bounds: one mod only — the watcher's
undo is filtered to that mod and cancels only that mod's queued slots; the mod's files are
backed up whole first (restore by job); it never deletes a mod — a mod Proteus made for the
game's gear, which the undo would delete once empty, is refused (409 `proteus-made-mod`) at
the route and again in the watcher; the mod's collection setting and the auto refit
preference are recorded first and put back while still as the job left them, exactly as for
`refitWornNow`. No new threat class: it removes only auto refit's own refit options and
switches groups back to what they had before the refit, as the Settings button does.
Compiled out of every CI build like the rest of the harness.

**Amendment (2026-12-01, carrier off in place).** `equip` takes
`{"slot":…,"carrierOff":true}`: it takes Proteus's own invisible carrier off that slot in
place, through the same Glamourer path (Nothing, Once, key 0, no redraw) and the same
gate, so QA can reproduce an outside in-place slot change and watch Proteus put its
carrier back (a stale "shell drawn" verdict used to stop it). Only a slot holding the
carrier Proteus **recorded** there, by the item of the same Glamourer read (409
`no-carrier` otherwise); `carrierOff` must be the literal `true` and comes alone. Unlike
every other equip it records nothing on purpose, an exception to "equips are put back":
the item is Proteus's, not the player's, putting it back is the behaviour under test,
and a put-back writing it would race Proteus's own re-equip into the same slot.
Proteus's record stays, so Proteus (or its sweep) owns the slot afterwards. No new threat
class: it only removes an invisible piece Proteus itself put there, session-scoped.
Compiled out of every CI build like the rest of the harness.

**Amendment (2026-12-03, size set: installed bodies).** `refit`'s `bodies` also take
`mod:women:<folder>` / `mod:men:<folder>`: an installed body mod without a size list of its
own, its sizes read off its options. Bounds: the folder is only ever looked up among the
body mods Penumbra lists (never joined onto a path), and a key with a separator, `.`, `..`
or nothing after the prefix is refused (400). Offering reads the body index, and derived tables
are built, only when such a key is asked (`InstalledKeys` reads the index on every refit, as
before). Skipped bodies keep their two reasons: `not-installed` (no installed mod for the key,
whose race the pieces fit) and `not-offered` (the pieces' race or parts don't fit, or the key is the mod being refit
itself: a body mod never gets sizes of itself, as in the Studio). No new
threat class: it writes only the sizes "Make every size" already writes, into the mod asked,
after the same backup. Compiled out of every CI build like the rest of the harness.

**Amendment (2026-12-07, read-only Studio pick probe).** `GET /studio/pick-probe` answers what a
click would pick on the live character along a ray (a screen point, or aimed through a worn
model's triangle): per worn model its hit with and without the parts the game hides, the pick
winner, and the Studio target's hit. It runs the Studio's own pick and target hit code on the
framework thread with its own pose, poser and buffers, and reads only game memory the plugin
already reads each frame (worn models, their attribute and shape masks, the camera, the pose).
It writes nothing — no file, mod, collection setting, character, Studio or session state, and
nothing to put back; it fills only the in-memory caches a frame fills. Paths in the answer are
scrubbed as every Studio answer is. No new IPC and no new threat class. Compiled out of every
CI build like the rest of the harness.

**Amendment (2026-12-15, overlay row matcaps).** `sidecar-edit` also takes `matcap`, an
image name, or `""` or null to clear it, so QA can put a matcap on one colour row of a Proteus overlay (plan
overlay-row-matcap). It edits the same sidecar field the Colors window's picker does, with
the picker's own rule (one per overlay), through the same backed-up, ledgered, locked save
as a colour and put back the same way. The name must be a bare `.png`/`.dds`/`.tex` file
name (no path), checked before anything is written; the route copies nothing (the composite
reads the image from the mod, the global folder or Proteus's set, and copies only when the
picker asks). `/sidecar` lists each row's `matcapA`/`matcapB`; `/state.shellMatcaps` lists
what the last composite did with each, read from memory (mod folder and image names, scrubbed
as the rest of `/state`). The composite it sets off rewrites only Proteus's own output mod. No
new IPC and no new threat class. Compiled out of every CI build like the rest of the harness.

**Amendment (2026-12-16, part switch cleanup).** `studio-reconcile` runs the Studio's cleanup
of part switches deleted in Penumbra on the harness session's mod (plan ghost-part-switches),
and `studio-switch` stages one part switch and presses Write, both through the panel's own
code on the framework thread. They write into that mod's models, `meta.json` and
`Proteus/parts.json`, as the Studio's own Refresh and Write do. The threat: a local caller with
the token can rewrite a mod's switches. Mitigations: the token; local builds only, compiled
out of every CI build; only the mod the harness opened (`studio-open`), refused once the model
or its files changed since; each job backs the whole mod up first (`PartSwitch`), so a part
switch job is undone by `POST /actions/restore {"job":"<id>"}`, not by put-back (put-back
neither lists nor restores them; `restore {mod}` alone still picks only refit and hair-port
backups). The harness's hold on the session's mod is lifted for that one call only: every
automatic cleanup pass stays held while the session lasts. `GET /studio` also shows the
switch record and why each switch is live, read from memory and the manifest; names are
scrubbed. No new IPC and no new threat class.

**Amendment (2026-12-16, old Bibo skin).** `POST /actions/old-bibo-skin` switches the old
Bibo skin fix (`enabled`) or runs its two Settings buttons: `fixWornNow`, and `undoWorn`
(optionally `"decline":false`, so QA leaves no decline behind) (plan old-bibo-skin). The fix
renames a worn mod's women's `_b` skin material to `_bibo` in the mod's own .mdl, in place,
behind a backup, a record and the backup-order stamps; the harness adds no write path of its
own: it starts the same runs the buttons do, on the Gear variants walk (409 `busy` while that
walk, the shader upgrade or auto refit is working), and every field is validated before
anything changes. `/state.oldBiboSkin` lists what was renamed and left, with the served
`_bibo` file given inside its mod folder (never a full path) and the vote's numbers, scrubbed
as the rest of `/state`. `undoWorn` is another narrow exception to "never deletes a backup": a
file's `biboskin-backup` copy is removed only once the original is back in place, or when the
author's update has already replaced the renamed file (and never while another feature's backup
of it stands). No new IPC and no new threat class. Compiled out of every CI build
like the rest of the harness.

**Amendment (2026-12-16, gear bindings).** `GET /bindings/gear` reads the gear-binding
engine's state, and `POST /actions/gear-binding` takes exactly one of `enabled` (a session
override of the saved toggle), `bind` (a **session-only** binding of a slot's worn item; a key
with a saved binding is refused, the saved store is never written) and `unbind` (a session
binding only) (plan gear-bindings). Each is recorded first in `binding.json` and put back from
memory. While the harness has any change recorded, every permanent mod-setting write gear
bindings make is recorded there too, and put back while still as left; with nothing recorded
they are not. Put-back first holds gear bindings and rolls the gear engine back to its state
before the session's first recorded change, then releases the hold in a `finally`, so a put-back
that throws never leaves gear bindings held. Pre-session pieces no longer worn after put-back
are put back at release, with unrecorded writes, and only once every gear-written setting has
been restored; a put-back that threw, or that left a gear write recorded, releases without that
work, and the next put-back always quiesces. A bound-design takeover during the session
(harness-caused or not) ends the gear put-back records of pieces applied before it, and the
takeover logs which: harness put-back does not restore them, so a mod such a piece changed is
put back to that piece's value and keeps it even once the piece comes off, and its value from
before the piece went on is not recovered. `HarnessHost.Stop` ends the gear-binding harness
state. No new IPC and no new threat class: the writes are the same Penumbra settings writes
the feature makes. Compiled out of every CI build like the rest of the harness.

**Amendment (2026-12-17, player collection probe).** `GET /state` gains `collectionProbe`: Penumbra's
object lookup for the local player (P4's `objectValid`, `individualSet`, effective collection id)
next to the collection Penumbra drew the player with (P36 `Penumbra.GetDrawObjectInfo.V5`'s id and
an outcome word), and the CN-client fallback id the plugin published (plan cn-player-collection).
Read-only and ids only: no names, no character name. It asks P36 on the framework thread (which
may fill Penumbra's own resolve cache, as drawing does) and never touches the plugin's published
answer, its watch or its change detector; it writes nothing and leaves nothing to put back. P36
itself is a shipped gate, not a harness-only one. No new threat class. Compiled out of every CI
build like the rest of the harness.

**Amendment (2026-12-23, gear bindings switch off).** Taking a bound piece off now switches off
the mods it brought on (plan gear-auto-off). Each `ledger[]` record in `GET /bindings/gear` gains
`turnsOff` (the earlier state is unknown, so the record ends in a switch-off), and a session bind
of a worn item records its mods that are on. The release work after put-back follows the same
rule: a piece worn before the session that is not back on afterwards has its mods put back,
handed over or switched off, with unrecorded writes as before. The switch-off is one more of the
same Penumbra settings writes, recorded in `binding.json` like the others while the harness has a
change recorded. No new IPC and no new threat class. Compiled out of every CI build like the rest
of the harness.

## Consequences

Easier: QA can test the plugin in a running game unattended once the user turns
the harness on, and nothing about it can ship.

Harder: CodeQL never scans the harness (CI compiles it out), so its parser,
auth, dispatch and backup code get a careful human/agent review instead. A
developer shell that exports `CI=true` silently builds without it — the build
line and the check command say so. A global `-p:ProteusTestHarness=true` would
override the switch; no workflow passes one, and the release guard would catch
it.

**Amendment (2026-12-29, one worn piece, and wearing a Studio pick).** `auto-refit`'s `refitWornUndo`
also takes `slot`, which narrows the undo of one mod to one worn piece, through the code behind
that piece's own Undo button; the bounds of the 2026-12-01 worn-refit undo hold unchanged.
`studio-open` takes `wear`, which does what the player's click in the Studio's model list does:
it switches the model's option (and mod) on in the player's collection and equips an item that
wears it. The mod's collection setting is recorded before and put back through the same record
gear bindings use, and the equip goes through the harness's own `equip`, so the slot is put back
too. A mod under a temporary setting is refused (409 `held`), as a hold is not recorded. No new
IPC and no new threat class: both were already within reach of `matcap`'s select and `equip`.
Compiled out of every CI build like the rest of the harness.

**Amendment (2027-01-01, women's sizes of men's shoes).** `refit`'s `bodies` also take a
women's body with `@men` ("rue@men"): women's models of the shoes and gloves women borrow
from the men's model, as the Studio's "for women" rows make them. Three more optional
fields hold for that one run and are never saved: `ends` overrides "Include shoes and
gloves", `madeOn` names the "Made on" body's folder and `madeOnSize` its size. They are
checked before the backup (`made-on-not-a-body`, `made-on-size-unknown`), and what the run
writes is restored from that backup as any refit is.

**Amendment (2027-01-01, Copy Logs' screenshot).** Copy Logs now takes a picture of the
game in every build, so the capture code the harness used moved out of `Proteus/TestHarness/`:
`CaptureGate` and `FramePng` to `Proteus/Services/`, the viewport read to
`Proteus/Interop/ViewportCapture.cs`. These ship by design. The harness still does not: no
production code needs a type in the `Proteus.TestHarness` namespace, and the release guard is
unchanged. The harness build also takes the word `copylogs` (`/proteus copylogs`, or a line in
the dev-command file), which runs the Settings tab's Copy Logs; it opens no new network surface.

**Amendment (2027-01-01, hair flow and shine).** `studio-comb`, `GET /studio/flow` and
`studio-shine` drive the Studio's Hair flow tool on the harness session's model (plan
hair-flow-brush). `studio-comb` runs one stroke, or Set from UVs, through the tool's own
code and saves it into the model as a drag does. `studio-shine` starts the tool's own job,
which rewrites the hair's mask textures in the mod in place behind the brush's backups.
The threat: a local caller with the token can rewrite a hair mod's model and its masks.
Mitigations: the token; local builds only; only the mod the harness opened, refused once
the model or its files changed since; the texture paths come from the tool's own lookup,
never from the body, and go through the same containment check (`ModPath`). Both are
recorded with the session and undone by put-back through Undo saved changes, which waits
for a running job. Between actions a texture whose size and write time stand is not hashed
again; put-back always hashes. No new IPC and no new threat class. Compiled out of every CI
build like the rest of the harness.

**Amendment (2027-01-02, necklaces and bracelets).** `POST /actions/show-accessories` switches the
setting (`enabled`) or runs its two Settings buttons: `showWornNow`, and `undoWorn` (optionally
`"decline":false`, so QA leaves no decline behind) (plan show-accessories). The feature sets two
visibility bits in the worn chest piece's mod manifest, recorded and undoable; the harness adds no
write path of its own: it starts the same runs the buttons do, on the Gear variants walk (409 `busy`
while that walk, the shader upgrade or auto refit is working), and every field is validated before
anything changes. `/state.showAccessories` lists what was shown and left, by mod folder name only,
scrubbed as the rest of `/state`. No new IPC and no new threat class. Compiled out of every CI build
like the rest of the harness.
