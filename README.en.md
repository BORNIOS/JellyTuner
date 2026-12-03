<div align="center">

<br>

🌐 &nbsp;[**Español**](README.md)&nbsp; · &nbsp;**English**

<br>

<img src="Jellyfin.Plugin.JellyTuner/Resources/logo.png" alt="JellyTuner" width="640">

**Jellyfin plugin** that turns your IPTV channels into a **native Live TV provider**,
with automatic token renewal, backup sources and an automatic EPG guide —
**no external tuner and no transcoding**.

<br>

[![Last Commit](https://img.shields.io/github/last-commit/BORNIOS/JellyTuner?style=flat-square&color=00A4DC)](https://github.com/BORNIOS/JellyTuner/commits/main)
[![CI Build](https://img.shields.io/github/actions/workflow/status/BORNIOS/JellyTuner/build.yaml?style=flat-square&color=00A4DC&label=CI)](https://github.com/BORNIOS/JellyTuner/actions/workflows/build.yaml)
[![Jellyfin](https://img.shields.io/badge/Jellyfin-12.1%2B-00A4DC?style=flat-square&logo=jellyfin&logoColor=white)](https://jellyfin.org)
[![Downloads](https://img.shields.io/github/downloads/BORNIOS/JellyTuner/total?style=flat-square&color=00A4DC)](https://github.com/BORNIOS/JellyTuner/releases)
[![License](https://img.shields.io/github/license/BORNIOS/JellyTuner?style=flat-square&color=555)](LICENSE)

</div>

---

## 🧭 What is JellyTuner?

With IPTV every channel is a web address, and those addresses are often troublesome: some change every few minutes, others hide the video behind a web page and others carry a token that expires. **JellyTuner is the middleman**: Jellyfin asks it for the channel, the plugin resolves it, keeps it alive and hands it over. Channels show up in Jellyfin's **Live TV** like any TV channel, on every client.

---

## 🆕 What's new in 2.0

> **Coming from JellyTV?** The plugin was renamed to **JellyTuner** and Jellyfin treats it as a new plugin. Install JellyTuner, open **Dashboard → Plugins → JellyTuner → Overview** and press **Import from JellyTV**: it brings channels, backups, proxies, EPG sources, accounts and settings in one step. Then uninstall JellyTV.

- 🔐 **Xtream Codes accounts** with per-category import. A channel uses **a single connection** of the account however many clients watch it, and the health check never spends the last free connection.
- 📟 **STBEmu (MAC) portals** as one more Catalog provider.
- 📺 **New free providers:** Canela TV and The Roku Channel (channels without DRM only).
- 🏷️ **Dedicated channel types:** Direct, FAST, Extracted (formerly "Tokenized"), Xtream Codes and STBEmu.
- 📶 **Adaptive quality without transcoding** on FAST channels: the channel opens fast at a light quality and climbs to 720p or 1080p on its own (never 4K). If the network slows down, the player drops quality to keep playing and climbs back once it settles.
- 🩹 **Sturdier relay:** a segment or playlist that hangs is retried instead of cutting the channel, and ad breaks no longer freeze the picture.
- 🪪 **More accurate identity:** a channel named like one in your provider guides is recognised automatically, and its country keeps it from taking another country's guide.
- 🌐 **Fully English panel**, including the server's progress and error messages.
- ⚡ **Turning a channel on or off** shows up in Live TV instantly.

---

## ✨ Features

- 📡 **Native Live TV provider**: no external M3U tuner needed.
- 🔀 **Five channel types** (Direct, FAST, Extracted, Xtream Codes and STBEmu), set per channel.
- 🔑 **Automatic tokens**: follows redirects, iframes and `.m3u8` links embedded in pages, and renews the token before it expires or as soon as the provider rejects it.
- 🛡️ **Backup sources**: each channel can have several sources; if one goes down, the next live one is used.
- ⚡ **No transcoding**: the relay rewrites HLS and serves segments from memory.
- 📚 **Provider catalog**: Pluto TV, Plex, Tubi, Runtime, Canela TV, The Roku Channel, plus your Xtream Codes and STBEmu accounts.
- 📺 **Automatic EPG guide** based on each channel's identity, plus your own XMLTV sources.
- 🪪 **Channel identity** from iptv-org and your provider guides: country, `tvg-id`, logo and website.
- 🎬 **Optional TMDB enrichment** for the guide.
- 📋 **M3U playlist and XMLTV guide** for external apps (VLC, IPTV Smarters…), always through the relay.
- 🧩 **Per-country proxies** for geo-blocked catalogs or channels.
- 🌐 **English and Spanish panel**.

---

## ⚙️ Requirements

| | |
|---|---|
| **Server** | Jellyfin 12.1 or later |
| **Channels** | HLS (`.m3u8`) or MPEG-TS addresses, or accounts with the Catalog providers |
| **TMDB** *(optional)* | Free API key from [themoviedb.org](https://www.themoviedb.org/settings/api) |
| **PostgreSQL** *(optional)* | The [PostgreSQL Database Provider](https://github.com/BORNIOS/Jellyfin-Database-Providers-Postgres) plugin; without it, data is stored in JSON files |

### Limitations

- **DASH (`.mpd`)**, **progressive MP4** and **DRM** content (Widevine, PlayReady, FairPlay) are not supported. The relay works with HLS and MPEG-TS.
- Channels served through the relay use the server's **upload** bandwidth.
- The Catalog providers' APIs are unofficial: if a provider changes its own, it stops working until the plugin is updated.

---

## 🚀 Installation

### From the repository (recommended)

1. In Jellyfin go to **Dashboard → Advanced → Plugin repositories** and add:

   ```
   https://raw.githubusercontent.com/BORNIOS/JellyTuner/main/manifest.json
   ```
2. In **Catalog**, find **JellyTuner** and install it.
3. Restart Jellyfin and open **Dashboard → Plugins → JellyTuner**.

### Manual

1. Download the latest ZIP from [**Releases**](https://github.com/BORNIOS/JellyTuner/releases).
2. Extract it into a `JellyTuner` folder inside the plugins directory (`/config/plugins/` on Docker, `%LOCALAPPDATA%\jellyfin\plugins\` on Windows).
3. Restart Jellyfin.

---

## 🏁 Getting started

1. **Add channels**: by hand in the **Channels** tab (paste the address and pick the type), or from **Catalog** (free providers or your accounts).
2. **Sync the guide** in **EPG guide**. The automatic guide finds the schedule of every channel it can identify.
3. Open **Live TV** on any Jellyfin client.

### Panel tabs

| Tab | What it holds |
|---|---|
| **Overview** | General status, health check, quick access to the playlist and the guide, diagnostics and log |
| **Channels** | Channel table and editor: type, backup sources, logo, `tvg-id`, country, category, headers, identity and own guide |
| **Catalog** | Free providers and your Xtream Codes and STBEmu accounts, to pick what to import |
| **EPG guide** | XMLTV sources, sync and per-channel coverage |
| **Proxies** | Per-country proxies and their status |
| **Settings** | Live TV integration, public URL, User-Agent, TMDB, automatic guide, time zone, tasks and storage |

---

## 🔀 Channel types

| Type | When to use it | What the plugin does |
|---|---|---|
| 🟢 **Direct** | The address is already the final stream | Jellyfin opens it as is, without the relay |
| 🔵 **FAST** | A public channel with no authentication (and channels imported from free providers) | Serves it through the relay, strips ad markers and trims huge DVR windows |
| 🟠 **Extracted** | The address is a page or gateway that returns an `m3u8?token=…` | Follows redirects and iframes, extracts the `m3u8` and keeps the token valid |
| 🟣 **Xtream Codes** | A channel from an Xtream account | Serves it through the HLS relay with a single connection to the account |
| 🟤 **STBEmu** | A channel from a MAC portal | Requests one link per connection and keeps the portal heartbeat |

On an **Extracted** source you can tick **Session token** when the token lasts hours: the plugin resolves it once and shares it across all clients. Any source can have an **exit country**, and is then downloaded through a proxy in that country.

---

## 📡 How channels reach your clients

- **Direct** is delivered with the provider's address: real Direct Play, no relay.
- Everything else goes through JellyTuner's **relay**, which rewrites the HLS playlist and serves segments from memory. That keeps the token tied to the server's IP, cleans up ads and lets several clients share **a single connection** to the provider per channel.
- A **Direct** channel with an exit country or an hours-long DVR window also goes through the relay.

### Playlist for external apps

| Resource | URL |
|---|---|
| Playlist | `https://your-server/JellyTuner/m3u?key=<RelayKey>` |
| Guide | `https://your-server/JellyTuner/epg.xml` |

The playlist never contains the providers' addresses: every channel goes through the relay. **Overview → Quick access** has buttons to copy both URLs. The `RelayKey` works like a password: do not share it.

---

## 📚 Provider catalog

The **Catalog** tab imports free channels straight from each provider, with their logo, category and guide:

| Provider | Notes |
|---|---|
| **Pluto TV** | Catalog depends on the IP's country |
| **Plex** | Free channels with an anonymous token |
| **Tubi** | The catalog varies a lot by country |
| **Runtime** | Film and series channels |
| **Canela TV** | Spanish-language channels; different catalogs for Latin America and the United States |
| **The Roku Channel** | Only channels without DRM are offered; the first query is slow because every channel is checked |

- If a catalog channel matches one you already have, you can add it as a **backup source** of that channel instead of duplicating it.
- An imported channel does not store an address with a token: the plugin requests a current one every time it opens.
- **Geo-blocking:** each provider picks its catalog by the IP that asks. By default that is the server's; with *Query the catalogs from* you can use a proxy in another country, and imported channels keep downloading through that proxy.

### Xtream Codes and STBEmu accounts

With **Add provider** you register an **Xtream Codes** account (server, user and password) or an **STBEmu** portal (address and MAC). Their catalogs are huge, so they are browsed by **category**.

- **One connection per channel, not per viewer:** everyone watching the same channel shares the relay's connection.
- **The health check respects your connection limit:** if the account is full or one away from full, the channel is not probed and keeps its status.

---

## 🪪 Channel identity

Each channel can be identified in the [public iptv-org database](https://github.com/iptv-org/database) or in the channel lists of your provider guides. With the identity, the plugin **fills in what the channel lacks** (country, `tvg-id`, logo, website) without touching what you typed.

- **Search identity**, in the channel form, proposes candidates for you to pick.
- **Complete identity and logos**, in the Channels tab and before every guide sync, applies only exact, unambiguous matches. If a name exists in several countries and the channel has no country, it does not guess.
- An identity you confirmed by hand is never replaced.

---

## 🗓️ EPG guide

On every sync the guide is built by combining several sources: for each channel the best-covering one is chosen and the others fill the gaps.

- **Automatic guide** *(on by default)*: from each channel's identity, it downloads the public XMLTV guides of its countries and filters them to your channels.
- **Provider guides**: Catalog channels bring their provider's guide.
- **Your XMLTV sources** and an **own guide per channel** (a guide URL or a web page read with a recipe).
- **TMDB** *(optional)*: fills in programme titles, synopses and years.

The **EPG guide** tab shows each channel's coverage and which source was the primary one.

---

## 💾 Storage

Channels, proxies and EPG sources are stored in **PostgreSQL** when the [PostgreSQL Database Provider](https://github.com/BORNIOS/Jellyfin-Database-Providers-Postgres) is installed, or in **JSON files** otherwise. Choose it in **Settings → Storage**; the data model is described in [docs/SCHEMA.md](docs/SCHEMA.md).

---

## ❓ FAQ

<details>
<summary><b>How do I get the panel in English?</b></summary>

The panel follows your Jellyfin user's display language (**Settings → Display → Display language**); any language other than Spanish shows it in English. To force it without changing your user, append `&jtlang=en` to the plugin page's address. Scheduled task names follow the server's language.
</details>

<details>
<summary><b>Do I need an M3U tuner?</b></summary>

No. JellyTuner is a native Live TV provider. The M3U playlist is only for apps that are not Jellyfin.
</details>

<details>
<summary><b>Does it transcode or store the video?</b></summary>

No. Segments pass through memory and are not re-encoded. If Jellyfin transcodes a channel, it is usually because the client does not accept the format.

When the provider offers several qualities (FAST channels), the player gets the ones up to 1080p and picks among them based on your connection: it starts with a light one, climbs when it can and drops if the network slows down.
</details>

<details>
<summary><b>A channel has several sources — which one is used?</b></summary>

The first enabled one that is alive. If it fails to open, the plugin tries the next and remembers the one that worked.
</details>

<details>
<summary><b>My provider blocks the server's IP.</b></summary>

Add a proxy in another country under **Proxies** and pick it as the **exit country** on the channel's source.
</details>

<details>
<summary><b>Why won't a DASH, MP4 or DRM channel play?</b></summary>

The relay only handles HLS and MPEG-TS, and DRM content cannot be decrypted.
</details>

---

## 🧑‍💻 Development

```bash
dotnet build Jellyfin.Plugin.JellyTuner.sln -c Release

# Regression tests (HLS relay, guides, providers, translations)
dotnet run --project tests/JellyTuner.HlsRegression -c Release -p:RunAnalyzers=false

# Including checks against the real services (needs network)
dotnet run --project tests/JellyTuner.HlsRegression -c Release -p:RunAnalyzers=false -- --live
```

The panel is written in pieces under `Jellyfin.Plugin.JellyTuner/Configuration/Page/` and merged into `configPage.html` at build time. The source text is Spanish and the English translations live in `i18n.js`; the tests fail if any panel text or server message is left untranslated.

---

## 📄 License

**GPL-3.0**. See [`LICENSE`](LICENSE).

> JellyTuner is not affiliated with Jellyfin, iptv-org, TMDB or any of the providers mentioned. Use it only with content you have the right to access.
