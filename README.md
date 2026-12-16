# JTeamsNotify

JTeamsNotify observes the accessibility live-region events raised by Microsoft
Teams custom notification banners. Teams does not place these banners in
Windows Notification Center on the tested setup, so the Windows
`UserNotificationListener` approach cannot observe them.

## Shared Windows package

The ready-to-share build is
`artifacts\share\JTeamsNotify-0.3.4-widget-0.3.10-win-x64.zip`.
It contains a self-contained Windows x64 companion, the widget package, and
`SETUP.txt` with first-time setup, pairing, key regeneration, updates, and
troubleshooting. Recipients need iCUE 5.47 or later, Teams, and XENEON EDGE;
they do not need .NET installed separately or any development tools.

Extract the ZIP to a permanent folder, start the companion, import the widget,
allow its `127.0.0.1:38473` permission, and paste **Copy widget pairing key**
into the widget's **Connection > Pairing key** setting. Settings apply
immediately; there is no separate Apply button. Each recipient creates their
own key on first launch. Share the release ZIP, not your pairing key, Credential
Manager entry, or iCUE profile/settings export. The unsigned application must
comply with the recipient's Windows and organization security policies.

## Run the companion

For development, run the companion directly; package identity and signing are
not required:

```powershell
dotnet run --project .\src\JTeamsNotify.Companion
```

For normal use, publish to a stable path and start the executable:

```powershell
dotnet publish .\src\JTeamsNotify.Companion -c Release -r win-x64 `
	--self-contained false -o .\artifacts\companion
.\artifacts\companion\JTeamsNotify.Companion.exe
```

The purple **T** icon appears in the Windows notification area. Right-click it
to view the companion version, toggle **Start with Windows**, or **Exit**. The
startup option is per-user and does not require administrator access.
The menu also provides **Copy widget pairing key** and **Regenerate widget pairing key**.

The companion starts monitoring automatically and remains idle until Teams
raises an accessibility event. In Teams, open **Settings >
Notifications and activity** and select **Test notification**. Chat message
notifications must remain set to **Show in banner** because rendering the banner
causes the accessibility event.

The companion subscribes only to UI Automation `LiveRegionChanged` events.
WebView2 events are accepted only when their process ancestry leads back to
Teams.

Teams exposes sender, message preview, and conversation as one accessible toast
string without reliable field delimiters. The companion retains that full string
for up to 30 minutes. Treat its console and local API output as sensitive.

## Widget API

The companion exposes `http://127.0.0.1:38473/api/notifications` for the local
iCUE widget. All notification endpoints require an `Authorization: Bearer`
pairing key, including reads, event streams, dismiss, and clear.

After updating both the companion and the widget:

1. Start the companion and right-click its tray icon.
2. Select **Copy widget pairing key**.
3. In the widget's **iCUE setup**, under **Connection**, paste it into **Pairing key**.
4. Clear your clipboard and clipboard history afterwards. Treat the key as a password;
   clipboard synchronization may copy clipboard contents to other devices.

The widget declares network permission only for `127.0.0.1:38473`. Allow that
local connection when iCUE prompts during import or use; if previously denied,
enable it in the widget's iCUE permissions. No external-host permission is
requested. **Connection failed** can mean iCUE blocked the local connection,
the browser origin was rejected, or the companion is unavailable; the widget
shows a safe diagnostic and its browser origin, without displaying the key.

The companion generates a random 256-bit key and saves it in **Windows Credential
Manager > Windows Credentials > Generic Credentials**, named
`JTeamsNotify.WidgetApiKey`. Windows protects the companion's stored copy for the
current Windows user on this computer; it is not configured to roam. It survives
companion restarts. iCUE stores its own copy as a widget setting; do not assume that
copy is encrypted, and treat iCUE settings/profile exports as sensitive. No key is
embedded in the distributable widget or placed in request URLs.

To revoke a key, select **Regenerate widget pairing key** and confirm. Existing
event streams disconnect and the old key stops working. Copy the new key into
each widget's settings. If the stored credential is corrupt, remove only
`JTeamsNotify.WidgetApiKey` in Credential Manager and restart the companion to
create a new one, then pair again.

The API binds only to IPv4 loopback, validates the exact loopback Host header,
and accepts browser origins only from file-based widgets (`file://` in iCUE/Qt,
or `null` in other browsers) or its own
loopback address. Other browser origins fail closed. An opaque `null` origin is
not proof of a trusted widget; the pairing key provides authentication. CORS
preflights do not require a key but return no notification data. Neither file
origin is trusted without the pairing key. Responses use
`Cache-Control: no-store`. These measures do not protect against a compromised
Windows account, administrator access, or a malicious process impersonating the
loopback server while the companion is stopped.

The widget opens one Server-Sent Events connection at
`/api/notifications/events` using streaming `fetch` so it can send the key in a
header; browsers without streaming support fall back to authenticated polling
every 15 seconds. A missing or rejected key shows **Pairing required**.
Tapping a toast posts to its local dismiss endpoint. Records
can also be cleared together from the widget header, and expire after 30 minutes.
Expiry is pushed to connected widgets within 15 seconds, even when no new
notifications arrive.

In the widget's **iCUE setup**, under **Text filters**, enter phrases in
**Hide text (separate phrases with semicolons)**, for example
`all the vibes community; another noisy chat`. Add or delete phrases in that
field; leave it blank to show everything. No filter controls appear on the
widget display. Filters match any part of the full notification text,
ignore case, and hide matching existing and future entries from the list and
count. Multiple filters are combined as "hide if any match." Remove a filter to
show matching activity again, provided it has not expired or been dismissed.
Filters are managed by iCUE as widget settings; they do
not change Teams settings or remove records from the companion API. **Clear all**
still clears all companion records, including hidden ones.

Starting with widget 0.3.11, open **iCUE setup > Font** to choose **Font family**
(Segoe UI, Arial, Tahoma, or Consolas) and **Font size** (12–20 px for
notification text). The title, count, status, and empty-state text scale with
the notification text. Changes apply immediately; the defaults are Segoe UI
and 16 px.

This is a recent-activity list, not an authoritative unread list; accessibility
events do not report when Teams marks a message as read. Tapping dismiss removes
only the local widget record and does not change Teams state.

## Widget prototype

Install iCUE 5.47 or later and the official widget CLI, then run:

```powershell
npm install -g icuewidget-cli
$env:ICUEWIDGET_NO_UPDATE_CHECK = '1'
icuewidget validate .\widget
icuewidget package .\widget --output .\teams-activity.icuewidget
```

The development CLI otherwise makes automatic update checks to the npm registry.
To disable those checks persistently for future terminals:

```powershell
[Environment]::SetEnvironmentVariable('ICUEWIDGET_NO_UPDATE_CHECK', '1', 'User')
```

Installing/restoring dependencies still contacts the configured package registries.
The update-check setting does not prevent explicit installs, restores, or updates.

## Checks

```powershell
$env:ICUEWIDGET_NO_UPDATE_CHECK = '1'
node --test .\tests\widget.test.cjs
dotnet run --project .\tests\TrackerExpiry
dotnet build .\src\JTeamsNotify.Companion -c Release
icuewidget validate .\widget
```

The expiry check uses a stub accessibility monitor and waits for the real
15-second expiry timer without polling the tracker. The same runner also checks
API authentication, allowed origins and Host headers, authenticated mutations,
stream disconnection/key revocation, and Credential Manager persistence. It uses
an ephemeral loopback port and removes its uniquely named test credential.
