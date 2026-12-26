<img src="brand/cfpublish.svg" width="72" alt="">

# CFPublish

**English** · [Türkçe](README.tr.md)

A Windows desktop app for managing Cloudflare Pages, static Workers sites and R2. It is not an official Cloudflare product.

- **Publish:** Uploads the folder you choose to the selected Pages project, or to a Worker with static files, with one button and no zipping. Each site's folder is remembered separately. Only new and changed files are sent.
- **Files:** Browse folder by folder in the Computer, R2 and Site tabs. There are shortcuts for the desktop, downloads, drives and site folders, search within a folder (Ctrl+F), sorting by column and a right-click menu. You choose the bucket and the site on the same screen. R2 files are deleted only after you confirm.
- **Copy URL in R2:** Right-click a file and choose **Copy URL** to get its public address: the custom domain connected to the bucket, or its r2.dev address if that is turned on. If the bucket is not public, the app says so instead of copying a link that does not work.
- **Drag and drop in R2:** Your computer and R2 sit side by side in two panes. Drag files and folders in either direction, from File Explorer to R2, or from R2 to File Explorer or the desktop. Dropping onto a folder inside R2 moves; holding Ctrl copies. Existing files are never overwritten without asking.
- **Browser:** See your live site inside the app, with **View site** on the Publish screen or the Browser screen. It does not use the browser cache, and it refreshes when you publish. If a domain has its own Cloudflare cache rules, Cloudflare itself may still serve an older copy for a while.
- **Settings:** API token, account, R2 data location and language. The app follows the Windows language: Turkish on Turkish Windows, English otherwise. You can change it at the top of the Settings screen.

## Installation

1. Download `CFPublish-Kurulum.exe` (the setup file) from the [latest release](https://github.com/noctova/CFPublish/releases/latest).
2. Open it and click **Install and open**.

Node.js, .NET, Wrangler and administrator rights are not needed. Windows 10/11, 64-bit. The built-in browser uses Microsoft's WebView2 Runtime, which comes with Windows 11 and is already on most Windows 10 computers; if it is missing, everything else still works and the app shows where to get it. You can also [build it yourself](#development).

The setup file is not digitally signed, so Windows may show "Windows protected your PC". If you downloaded it from this repository, you can open it with **More info**, then **Run anyway**. The file's SHA-256 hash is in the release notes; compare it in PowerShell with `Get-FileHash CFPublish-Kurulum.exe`.

### First-time setup

1. In the Cloudflare dashboard, create a custom Account API Token with these permissions: **Account · Cloudflare Pages · Edit**, **Account · Workers Scripts · Edit** and **Account · Workers R2 Storage · Edit**. If you have no Worker sites, leave out Workers Scripts; that permission can change every Worker in the account.
2. In CFPublish, open **Settings**, enter the token and the Account ID, and click **Save and connect**.
3. Choose your site and its folder on the **Publish** screen, and your bucket on the **Files** screen.

The site and the bucket must already exist in Cloudflare.

## Security

- The token is stored in `%APPDATA%\CFPublish\token.bin`, encrypted with Windows data protection (DPAPI). It can't be opened with another Windows account.
- The app keeps no logs. It connects to Cloudflare, and the built-in browser also connects to the sites you open in it. The browser is Microsoft's WebView2, which may make its own connections to Microsoft, for example for SmartScreen.
- The built-in browser runs in private mode, so cookies and history are not kept. The pages it shows have no access to the app or the token.
- `.env*`, `.git` and `node_modules` are not published.

## Limits

- Static sites only. If there is a `functions` folder or a `_worker.js` file, publishing does not start.
- Workers that contain code are not published to. A static Worker's settings, bindings and addresses are kept; if the new version's settings don't match the live version, it is not put live.
- Moving in R2 means copying and then deleting the original. The original is not deleted until the copy is verified. Files over about 5 GB can't be moved inside R2.
- For sites, Cloudflare accepts at most 25 MiB per file.
- Cloudflare doesn't list the files in a deployment. The Site tab shows the record CFPublish keeps of its own deployments (`%APPDATA%\CFPublish\yayinlar`, last 50 deployments; file names and sizes only).

## Development

Requires the .NET 10 SDK. `build.ps1` runs the tests and produces `artifacts/CFPublish-Kurulum.exe`.

`tools/FakeCloudflare` is a local fake server for trying things without touching a real account. Start the Debug build with the environment variables `CFPUBLISH_FAKE=http://localhost:8799` and `CFPUBLISH_DATA=<empty folder>`.

Interface text is written in Turkish and English side by side: `T("Türkçesi", "English")` in code, `{app:T 'Türkçesi', 'English'}` in XAML.

Logo: `brand/cfpublish.svg`. The icon files are generated with `tools/make-icon.ps1`.

## License

[MIT](LICENSE). Components from others: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
