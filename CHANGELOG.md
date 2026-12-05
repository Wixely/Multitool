# Changelog

The release workflow publishes the section whose heading matches the tag's version.

## 0.1.0

The first release of Multitool, the Windows home for Wixely applications.

- **Install and update** Shade, Bantz, CursorGoblin, Kino, portsnuffer, and MCPHub, and any GitHub project you add. Every download is checked against its published SHA-256 and reviewed before anything changes. Updates carry settings forward, check that the new version starts, and roll back on failure.
- **Browse** the Wixely indexes, or anyone else's, to install portable apps or run installers once after they are verified.
- **Collections** keep the newest installer of everything you choose in a folder, such as a USB key, with older ones archived beside them.
- **Start at sign-in**, minimised, for Multitool and any installed app.
- **Start menu shortcuts** for every installed app, kept pointing at the active version.
- **Background checks** while Multitool is open, with a Windows notification when updates are found. Nothing installs until you review it.
- **Updates itself**: the verified new Multitool.exe replaces the old one, is checked to start, and is rolled back if it does not.
- **Advanced**: adopt copies of the apps you installed by hand once they match a published release, and export redacted diagnostics.

Download `multitool-v0.1.0-win-x64.exe` and run it; no installer, no administrator rights. Check it against the `.sha256` file.
