# iPhone test app

A small C# app that uses the same window code (Avalonia) as PlatMO. It answers two questions before the whole app is moved to the iPhone: can GitHub's free Mac build it without a paid Apple account, and does it open and work on an iPhone?

**The code compiles on Windows, but it has never been built on a Mac or opened on an iPhone.** This test is for finding that out.

## 1. Build it on GitHub
1. On github.com press **+**, then **New repository**. Any name works. Choose **Public**: GitHub's Macs are free there. Everyone can see the files, and nothing personal is in them.
2. On the new page press **uploading an existing file**. Drag in **everything inside this folder**: `app`, `.github`, `.gitignore` and `README.md`. Press **Commit changes**.
3. Open the **Actions** tab, then **iPhone app**. It starts by itself. If it doesn't, press **Run workflow**.
4. When it has finished, open that run. At the bottom under **Artifacts** there are two downloads: `PlatMO-Test-ipa` (the app) and `picture-and-log` (a picture of the app in a pretend iPhone, and what it wrote).

If it turns red, open the red step and copy its last lines.

## 2. Put it on an iPhone (from Windows)
1. Install [Sideloadly](https://sideloadly.io). Its page also says which iTunes and iCloud it needs.
2. Connect the iPhone with a cable and tap **Trust**.
3. Unzip `PlatMO-Test-ipa`, drag `PlatMO-Test.ipa` into Sideloadly, type your Apple ID and press **Start**. An extra Apple ID made only for this is safer than your main one.
4. On the iPhone: **Settings > General > VPN & Device Management**, tap your Apple ID, then **Trust**.
5. Newer iPhones also need **Settings > Privacy & Security > Developer Mode** on. The iPhone restarts once.

With a free Apple ID the app stops opening after 7 days. Do step 3 again then.

## 3. What to try
Press the three buttons: the server (type its address), the internet and the microphone. Turn the phone, scroll, and type something.
