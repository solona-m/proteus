# Proteus asset mirror

A Cloudflare Worker that edge-caches this repo's GitHub release assets. GitHub throttles anonymous
release-asset downloads; this puts a cache in front so repeat downloads are served by Cloudflare.
**GitHub stays the origin and the source of truth — this worker only caches.**

It is **optional**. With `ProteusAssets.MirrorBase` empty the plugin fetches straight from GitHub and
behaves exactly as it always did. The mirror is a preference, never a dependency: GitHub always stays
in the source list behind it, so a mirror outage degrades to a slower download, not a broken plugin.

---

## Setup

### 0. What you need

- A domain **on a Cloudflare zone** (any plan, Free is fine). Not optional, and not a `*.workers.dev`
  subdomain: workers.dev cannot use the Cache API or `cf.cacheEverything`, so a workers.dev
  deployment would proxy every byte from GitHub uncached — strictly worse than no mirror at all.
  If you don't have one: register a domain anywhere, then Cloudflare dashboard → **Add a site** and
  follow the nameserver instructions. Roughly $10/year and about 15 minutes of DNS propagation.
- Node.js, for `wrangler`.

### 1. Point the config at your domain

Edit [`wrangler.toml`](wrangler.toml) and uncomment/fill the `routes` block:

```toml
routes = [
  { pattern = "dl.YOURDOMAIN.com", custom_domain = true }
]
```

`dl.` is a convention, not a requirement — any hostname on a zone you own works.

**Use `custom_domain = true`, not a `zone_name` route.** The difference bites:

```toml
# WRONG for a hostname that has no DNS record yet:
routes = [ { pattern = "dl.YOURDOMAIN.com/*", zone_name = "YOURDOMAIN.com" } ]
```

A plain route only *attaches* the worker to a hostname that already resolves through Cloudflare — it
does not create the DNS record. Point one at a bare subdomain and `wrangler deploy` reports success,
prints your route, and every request then fails with `curl: (6) Could not resolve host`, which reads
like a broken worker rather than a missing record. A custom domain creates the DNS record and the
binding together. Note it takes **no `/*`** — a custom domain is a hostname, not a path pattern.

### 2. Deploy

```sh
cd worker
npm ci                 # the committed package-lock.json, exactly
npm test               # routing/caching/assets/deploy tests — no network or account needed
npm run deploy         # NEVER `npx wrangler deploy` — see "repo.json is a static asset" below
```

`npm run deploy` needs a Cloudflare token that can deploy Workers in `CLOUDFLARE_API_TOKEN` and the account
in `CLOUDFLARE_ACCOUNT_ID` (or a `npx wrangler login` session). It refuses to run with uncommitted changes
under `worker/` or from a commit no remote branch contains: it tags the deployed version with the commit,
and the plugins repo's redeploy checks that commit out (see below). Push first, then deploy.

### 3. Verify before you point the plugin at it

Do this now, not after shipping — a mirror that returns the wrong thing is worse than none.

**PowerShell** (what you get by default on Windows):

```powershell
# NOT $HOST — that is a reserved PowerShell automatic variable. And quote every URL: unquoted,
# PowerShell parses the "/" in $dl/uvmaps-v1/... as the division operator.
# `curl.exe`, not `curl`: bare `curl` is an alias for Invoke-WebRequest and ignores these flags.
$dl = "https://dl.YOURDOMAIN.com"

# (a) It serves the real file — the hash is the one pinned in UVMapDownloadService.MapFiles.
curl.exe -sL "$dl/uvmaps-v1/bibo_to_gen3_transfer.tif" -o map.tif
(Get-FileHash map.tif -Algorithm SHA256).Hash.ToLower()
# expect: 155e736ddfb78448552968cdac7cd32f76012c83d5488058387e9fc53bd61cba
Remove-Item map.tif

# (b) It actually caches. Run twice — the second must say HIT.
curl.exe -sI "$dl/uvmaps-v1/bibo_to_gen3_transfer.tif" | Select-String cf-cache-status
curl.exe -sI "$dl/uvmaps-v1/bibo_to_gen3_transfer.tif" | Select-String cf-cache-status

# (c) Range resume works. The plugin depends on this after a dropped connection.
# -L so the same command also works when pointed straight at github.com, which redirects.
curl.exe -sL -r 0-1023 -o NUL -w "%{http_code} %{size_download}`n" "$dl/uvmaps-v1/bibo_to_gen3_transfer.tif"
# expect: 206 1024   (see "Range on a cold cache" below if you get 200)

# (d) It is not an open proxy.
curl.exe -s -o NUL -w "%{http_code}`n" "$dl/uvmaps-v1/../../../etc/passwd"   # expect 404
curl.exe -s -o NUL -w "%{http_code}`n" "$dl/not-a-real-tag/thing.tif"        # expect 404
```

**bash / zsh:**

```sh
dl=https://dl.YOURDOMAIN.com

# (a) It serves the real file. 134217960 bytes, and the hash is the one pinned in
#     UVMapDownloadService.MapFiles.
curl -sL $dl/uvmaps-v1/bibo_to_gen3_transfer.tif | sha256sum
# expect: 155e736ddfb78448552968cdac7cd32f76012c83d5488058387e9fc53bd61cba

# (b) It actually caches. Run twice — the second must say HIT.
curl -sI $dl/uvmaps-v1/bibo_to_gen3_transfer.tif | grep -i cf-cache-status
curl -sI $dl/uvmaps-v1/bibo_to_gen3_transfer.tif | grep -i cf-cache-status

# (c) Range resume works. The plugin depends on this after a dropped connection.
# -L so the same command also works when pointed straight at github.com, which redirects.
curl -sL -r 0-1023 -o /dev/null -w '%{http_code} %{size_download}\n' \
  $dl/uvmaps-v1/bibo_to_gen3_transfer.tif
# expect: 206 1024   (see "Range on a cold cache" below if you get 200)

# (d) It is not an open proxy.
curl -s -o /dev/null -w '%{http_code}\n' $dl/uvmaps-v1/../../../etc/passwd   # expect 404
curl -s -o /dev/null -w '%{http_code}\n' $dl/not-a-real-tag/thing.tif        # expect 404
```

### 4. Switch the plugin over

In [`Proteus/Services/ProteusAssets.cs`](../Proteus/Services/ProteusAssets.cs):

```csharp
public const string MirrorBase = "https://dl.YOURDOMAIN.com/";
```

Trailing slash required. Then rebuild; the plugin will try the mirror first and fall back to GitHub
on any failure. Confirm in `dalamud.log` that the fetch URL is now your host.

### 5. (Optional) Move Dalamud's own download too

This is the lowest-value step — the plugin zip is ~1.6 MB — and the only one with **no client-side
fallback**, since Dalamud fetches exactly one URL. In the separate `solona-m/plugins` repo, point
`repo.json`'s `DownloadLinkInstall` / `DownloadLinkUpdate` / `DownloadLinkTesting` at
`https://dl.YOURDOMAIN.com/<tag>/latest.zip`, where `<tag>` is `v2608.309.0.0` or `testing-309`.

---

## Paths

`/<tag>/<file>` maps 1:1 onto `releases/download/<tag>/<file>` in **this** repo. The tag already
identifies the asset type, so there is no category segment for the client and the worker to disagree
about.

| Path | Origin |
|---|---|
| `/uvmaps-v1/bibo_to_gen3_transfer.tif` | `releases/download/uvmaps-v1/…` |
| `/effects-v1/hello.kitty.png` | `releases/download/effects-v1/…` |
| `/matcaps-v1/Gold.Metal.png` | `releases/download/matcaps-v1/…` |
| `/v2608.309.0.0/latest.zip` | `releases/download/v2608.309.0.0/…` |
| `/camera-tools/v2609.12.0.0/latest.zip` | the same, in `solona-m/camera-tools-ffxiv` |
| `/pickles/aiscan-v1/ffmpeg.exe` (and `.onnx`, `.onnx.data`) | the same, in `solona-m/Pickles-Playlist-Editor` |
| `/milieu/v2611.40.0.0/latest.zip`, `/milieu/testing-40/latest.zip` | the same, in `solona-m/milieu` |
| `/milieu/backdrops-v2/moon.atex` | the same, in `solona-m/milieu` |
| `/cue-cumber/v2612.125.0.0/latest.zip`, `/cue-cumber/testing-1/latest.zip` | the same, in `solona-m/PicklesPlayback` |
| `/hebe/v2612.8.0.0/latest.zip`, `/hebe/testing-1/latest.zip` | the same, in `solona-m/hebe` |
| `/` and `/README.md` | the project README, from `raw.githubusercontent.com` |
| `/ja`, `/ja/`, `/ja/README.md` (and `en de fr zh ko es ru`) | that language's README — English is the repo root, the rest are `docs/README.<lang>.md` |
| `/TROUBLESHOOTING.md`, `/For%20Creators.md`, `/TERMS.md` | the docs the README links to (TERMS.md is the Terms of Service) |
| `/milieu`, `/milieu/`, `/milieu/README.md` | Milieu's user README, from the milieu repo's `test` branch |
| `/milieu/icon.png` | Milieu's icon, same branch |
| `/cue-cumber`, `/cue-cumber/`, `/cue-cumber/README.md` | Cue-cumber's user README, from the PicklesPlayback repo's `main` branch |
| `/cue-cumber/icon.png` | Cue-cumber's icon, same branch |
| `/hebe`, `/hebe/`, `/hebe/README.md` | Hebe's user README, from the hebe repo's `main` branch |
| `/hebe/icon.png` | Hebe's icon, same branch |
| `/repo.json` | a **static asset** (see below); the worker proxies `solona-m/plugins` `main` only if the asset is missing |

### repo.json is a static asset

Every Dalamud client fetches `/repo.json` on every startup and every list refresh: about 79% of this
worker's requests in November 2026 (103,894 of 131,943 in one day). Every request to a worker runs it, even
a cache hit, and the free plan's 100,000 Worker requests a day are shared by every worker on the account. A
**Workers static asset** is served by Cloudflare without running the worker, and static asset requests are
free and unlimited.

- `static/` is the assets directory (`[assets]` in `wrangler.toml`). It holds `_headers`, committed, and
  `repo.json`, which `scripts/deploy.mjs` writes for the length of a deploy (from the GitHub contents API, or
  `--repo-json <path>`), validates (a non-empty JSON array) and deletes again afterwards.
- `_headers` gives it `Content-Type: application/json; charset=utf-8`, `Cache-Control: public, max-age=300`
  (the proxy's old TTL) and `X-Proteus-Mirror: asset`. `_headers` itself is never served: `/_headers` is a 404
  from the worker.
- Only the exact path matches (`html_handling = "none"`); anything else reaches the worker as before
  (`not_found_handling = "none"`, never an asset 404 page). There is **no `run_worker_first`**: it would run,
  and bill, the worker for every request again.
- **Fallback.** A deploy that shipped no `repo.json` falls through to the worker, which proxies it from
  `solona-m/plugins` `main` exactly as it always did (`X-Proteus-Mirror: raw`). A failed sync can never break
  installs.
- **Never `npx wrangler deploy`.** It ships whatever is in `static/` (normally no `repo.json`, so the fallback
  answers and costs Worker requests again) and leaves the version untagged, so the plugins repo's next
  redeploy fails until `npm run deploy` is run.
- `npm run dev` does the same as deploy, locally: writes `repo.json`, runs `wrangler dev`, deletes it on exit.

Which one answered, after any deploy:

```powershell
curl.exe -sI https://dl.solona.info/repo.json | findstr /i x-proteus-mirror   # asset = static; raw = the worker
```

### Redeployed from solona-m/plugins

A static asset only changes on a deploy, so `solona-m/plugins`' `.github/workflows/deploy-repo-json.yml`
keeps it current. It runs on a push to `main` that touches `repo.json`, after every Sync run (Sync pushes with
`GITHUB_TOKEN`, which triggers no push workflow) and by hand:

1. If the live `/repo.json` is byte-identical to `main`'s and says `X-Proteus-Mirror: asset`, it stops.
2. Otherwise it reads the **live** version's tag (the Proteus commit `npm run deploy` recorded), checks out
   exactly that commit's `worker/`, runs `npm ci --ignore-scripts`, and `npm run deploy`s it with `main`'s
   repo.json. It never deploys a branch head, so worker code goes live only when the owner deploys it, and a
   dashboard rollback is followed. It re-reads the live tag just before deploying and stops if a hand deploy
   landed during the run; if one lands in the seconds between that check and the upload, the run fails loudly
   afterwards ("… was replaced by …; redeploy it with npm run deploy").
3. It checks the live file again and fails the run (GitHub emails) if it still differs. The next run heals a
   failed one; Sync runs daily.

It needs the repository secret **`CLOUDFLARE_API_TOKEN`** in `solona-m/plugins`: a custom Cloudflare token
with *Account → Workers Scripts → Edit* on this account and *Zone → Workers Routes → Edit* on `solona.info`
(not the "Edit Cloudflare Workers" template as-is, which adds KV and R2). Workers Scripts is account-wide, so
the token can overwrite every worker on the account: keep it in that one secret. Give it no expiry, or set a
reminder: an expired token freezes `/repo.json` at its last deploy.

The first `npm run deploy` with this setup must come from the owner, so the live version carries a tag; until
then the workflow fails, saying so.

### A second plugin

Camera Tools' release zips are mirrored under a `/camera-tools/` prefix, resolving against
`solona-m/camera-tools-ffxiv` instead of this repo. Only its zips are here: its listing is inside the
same `repo.json` already proxied at `/repo.json`, and it ships no icon or documents.

Proteus's own paths deliberately keep no prefix. `ProteusAssets.BaseUrls` builds them as
`MirrorBase + tag + "/"` in every shipped build, so moving them behind a prefix would break every
copy of the plugin already installed. A new plugin gets a prefix of its own; the original stays bare.

### A third origin: Pickles Playlist Editor

Pickles Playlist Editor's AI-score downloads are mirrored under `/pickles/`, resolving against
`solona-m/Pickles-Playlist-Editor`. Only `aiscan-v<N>` tags and `.exe`, `.onnx` and `.data` files match,
which is exactly what that repo's `upload-aiscan.yml` publishes; the app pins each file's size and SHA-256
(`Tools/AiAssets.cs`) and falls back to GitHub on a 404, so it works before this route is deployed.

The largest file is the 227,823,104-byte `ffmpeg.exe`, under the 512 MB cacheable-object limit. After a deploy,
check a throttled cold download end to end before trusting the cache:

```powershell
curl.exe -sL --limit-rate 2M "https://dl.solona.info/pickles/aiscan-v1/ffmpeg.exe" -o ff.exe
(Get-Item ff.exe).Length                                   # 227823104
(Get-FileHash ff.exe -Algorithm SHA256).Hash.ToLower()     # 589e50b766d251afdf181dd664d40bd94407e200b019989fd7468c7d118a28d0
curl.exe -sI "https://dl.solona.info/pickles/aiscan-v1/ffmpeg.exe" | findstr /i cf-cache-status   # HIT
```

### A fourth origin: Milieu

Milieu's release zips and its bundled scenes are mirrored under `/milieu/`, resolving against `solona-m/milieu`.
Zips use the same tag shapes as Proteus (`v<version>`, `testing-<n>`). Scenes match only `backdrops-v<N>` tags and
lowercase alphanumeric `<stem>.atex` files, which is exactly what Milieu's `tools/publish-backdrops.ps1` uploads; the
plugin pins each file's size and SHA-256 (`Milieu/Assets/BackdropPins.cs`) and falls back to GitHub on any failure.

Each scene is a pre-converted 8192x4096 BC7 texture of 44,739,312 bytes, under the 512 MB cacheable-object limit.
After a deploy, check one end to end before trusting the cache:

```powershell
curl.exe -sL "https://dl.solona.info/milieu/backdrops-v2/moon.atex" -o moon.atex
(Get-Item moon.atex).Length                                  # 44739312
(Get-FileHash moon.atex -Algorithm SHA256).Hash.ToLower()    # 74d3deb3519573150760287fd876eed2fa88f8735778e11456515a353bd64f5f
curl.exe -sI "https://dl.solona.info/milieu/backdrops-v2/moon.atex" | findstr /i cf-cache-status   # HIT
```

### A fifth origin: Cue-cumber

Cue-cumber's release zips are mirrored under `/cue-cumber/`, resolving against `solona-m/PicklesPlayback` (the repo
keeps the plugin's internal name). Zips use the same tag shapes as Proteus (`v<version>`, `testing-<n>`). Its README
page (`/cue-cumber`) and icon (`/cue-cumber/icon.png`) come from that repo's `main` branch, its release line, so a push
to its `test` branch changes nothing here. The README's links must stay absolute (that repo's `ReadmeTests.Readme_LinksAreAbsolute`, in DistributionTests.cs, pins it).
Its builds before it went public stay in the unlisted bucket under `/u/`.

After a deploy, check it end to end:

```powershell
curl.exe -sI "https://dl.solona.info/cue-cumber/icon.png"                                      # 200, image/png
curl.exe -s -o NUL -w "%{http_code}" "https://dl.solona.info/cue-cumber/v1.0/payload.exe"     # 404
```

### A sixth origin: Hebe

Hebe's release zips are mirrored under `/hebe/`, resolving against `solona-m/hebe`, with the same tag shapes. Its README
page (`/hebe`) and icon (`/hebe/icon.png`) come from that repo's `main` branch, so a push to its `test` branch changes
nothing here. The README's links must stay absolute (that repo's `ReadmeTests.Readme_LinksAreAbsolute` pins it).

### Documents render for browsers, stay raw for tools

Every document path negotiates on `Accept`:

- `Accept: text/html` (any browser) → a rendered, styled HTML page
- anything else (`curl`, scripts, `*/*`) → the markdown source, byte for byte

Nothing needs a different URL, and nothing that consumes these programmatically changed.

Two details that are easy to get wrong if this is ever refactored:

- **The variant is part of the cache key** (`?view=html`), not just a `Vary: Accept` header.
  Cloudflare's Cache API keys on URL alone and *ignores* `Vary` — so a single key for both variants
  would serve whichever arrived first to everyone afterwards, HTML to `curl` or markdown to every
  browser, at random. `Vary` is still set, for downstream caches that do honour it.
- **Paths are looked up decoded**, so `/For%20Creators.md` and a literal space are one document rather
  than two cache entries and two upstream fetches. A malformed escape falls through to a 404 instead
  of throwing.

Relative links in the rendered output are rewritten. They are written for a **checkout**, so they are
first resolved against the document's own path in the repo — `../README.md` means something different
in `docs/README.ja.md` than it does at the root — and only then looked up. A link to a document this
mirror serves stays here; anything else goes to `github.com/solona-m/proteus/blob/main/…`, so a doc
added upstream later degrades to a working link rather than a 404.

### The README also negotiates on language

The project README ships in the same eight languages as the plugin's UI. `/` and `/README.md` pick
one from the browser's `Accept-Language`, matching on the primary subtag (`zh-TW` → `zh`) and falling
back to English for anything unshipped. Nothing else in the mirror negotiates on language.

- **Only the rendered variant negotiates.** `curl https://dl.YOURDOMAIN.com/README.md` still returns
  the English source, byte for byte, whatever locale the machine is in. A script that wanted German
  would have to ask for it by name.
- **`/ja/README.md` (and `/ja/`, and `/ja`) is pinned.** Per-language paths ignore `Accept-Language` entirely, so
  a link someone shares shows the recipient what the sharer saw. The language switcher on the page
  links to these, including `/en/README.md` — a reader who clicks "English" from a German browser must
  not be bounced straight back into German.
- **The language is part of the cache key too** (`?view=html&lang=de`), for the same reason the HTML
  variant is: `Vary: Accept-Language` is set for downstream caches, and ignored here.
- English stays on the un-suffixed key rather than being redirected to the `/en/` entry — the bytes
  are identical, and one cache entry for the common case beats two.

The switcher is generated, not written: each README carries a plain `<!--i18n-->…<!--/i18n-->` block
of links so GitHub and a clone show one too, and the renderer strips that block and puts its own row
in the same place. `LANGS` in [`src/render.js`](src/render.js) is the single list — add a language
there and to `docs/`, and the paths, the switcher and the negotiation all follow.
`ReadmeTranslationTests` in `Proteus.Tests` fails the build if a translation is missing or has drifted
structurally from the English source.

Rendering uses `marked`, which does **not** sanitise — raw HTML in the source passes through. The only
raw HTML in these documents is the `<!--i18n-->` markers, which are stripped before parsing. Every
document here comes from `solona-m/proteus`, Milieu's README on `solona-m/milieu`'s `test` branch, or the READMEs of
Cue-cumber (`solona-m/PicklesPlayback`) and Hebe (`solona-m/hebe`) on their `main` branches: same owner, no automation that can push to any of them, and anyone who could inject into them can already ship a
plugin listed in the same `repo.json`. So this is a trust argument rather than a safety one. Do not point
the renderer at markdown from anywhere else without adding a sanitiser.

This file is maintainer documentation and is **not** served by the worker (`/mirror.md` is a 404).

The project docs, and Milieu's README, are proxied live with a 15-minute TTL, because their whole value
is being current and they should not need a worker redeploy to update. They are mutable, so none of
them take the assets' one-year TTL.

Every one is immutable, which is what makes the one-year TTL safe: a tag's assets are never replaced,
and the upload workflows refuse to overwrite an existing release. Revised content gets a new tag.

Each route is anchored with a tight character class. The path chooses the upstream URL, so a loose
pattern here would make this an open proxy for any file on GitHub.

## Notes

**Range on a cold cache.** On the very first request for an object the cache entry is still being
written, so a `Range` request falls through and gets the whole object with a `200`. That is safe, not
merely tolerable: `ResilientDownloader` treats "asked for a range, got a 200" as "this server ignores
Range" and restarts the file rather than appending to its partial. Re-run check (c) once the object is
cached and it will return `206` — this was observed exactly so on first deploy: `200 134217960` cold,
`206 1024` warm.

**A fresh hostname stays NXDOMAIN locally for a while.** If you queried the name *before* deploying,
your resolver has cached the negative answer and `curl` will keep failing with
`(6) Could not resolve host` even after the record exists. `Resolve-DnsName <host> -Server 1.1.1.1`
will show the truth. Either wait out the negative TTL or test through it:

```powershell
curl.exe -s --resolve dl.YOURDOMAIN.com:443:<cloudflare-ip> -o NUL -w "%{http_code}`n" https://dl.YOURDOMAIN.com/...
```

**Cost and scale.** Free-plan Workers cover 100k requests/day, shared by every worker on the account, and
objects up to 512 MB are cacheable (the maps are 128 MB). `/repo.json`, the bulk of the traffic, is a static
asset and does not count against that limit. The plugin-side fix — maps in the config directory, effects out of the plugin
zip — is what keeps this in ordinary territory: steady-state is roughly `new installs × 267 MB`
instead of the ~12 TB that the pre-fix re-download loop was generating. Serving that much in binaries
through a free zone is what [Cloudflare ToS §2.8](https://www.cloudflare.com/terms/) discourages, so
do not treat the mirror as a licence to skip the plugin-side fix.

**If it outgrows this.** Point the origin at an R2 bucket (zero egress fees). No plugin change is
needed — the plugin only ever knows the `dl.*` URL.
