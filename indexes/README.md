# Multitool indexes

An index is a JSON file that lists software and says where to download the latest version of each. Multitool's Browse page searches every index the user has added. The two files here are the default indexes:

- [apps.json](apps.json): portable apps. Multitool installs them, keeps them updated, and launches them from the library.
- [installers.json](installers.json): setup programs such as graphics drivers. **Run once** downloads one, verifies it, and starts it after the user confirms. Multitool does not track what it installs.

Any index item can also be added to an installer collection: a folder, such as a USB key, that keeps its newest download.

## Publishing your own index

Put an index file in any GitHub repository. Users add it from **Browse → Indexes** in one of three ways:

- the file's GitHub address, such as `https://github.com/you/tools/blob/main/indexes/apps.json`;
- its raw address;
- just `you/tools`, which adds `indexes/apps.json` and `indexes/installers.json` from the default branch, whichever exist.

Multitool fetches indexes again at start-up and keeps the last good copy when one cannot be reached. An index must be an https address and smaller than 2 MB.

An index is configuration, never a script. It names where each download comes from; Multitool does the fetching and checking. Index files cannot run commands, pass arguments to installers, or change Multitool's settings.

## Format

```json
{
  "schema": 1,
  "name": "Team tools",
  "description": "What this index is for.",
  "kind": "installer",
  "items": [
    {
      "id": "wireshark",
      "name": "Wireshark",
      "publisher": "Wireshark Foundation",
      "summary": "Network protocol analyzer.",
      "homepage": "https://www.wireshark.org",
      "tags": ["network", "capture"],
      "source": {
        "kind": "html",
        "url": "https://www.wireshark.org/download.html",
        "select": "a[href$='x64.exe']",
        "version": "Wireshark-(?<version>[\\d.]+)-x64"
      }
    }
  ]
}
```

The index's fields:

| Field | Meaning |
| --- | --- |
| `schema` | Always `1`. |
| `name` | Shown on every item from this index. |
| `kind` | `app` or `installer`: the kind of items that do not name their own. |
| `items` | The software. |

Each item's fields:

| Field | Meaning |
| --- | --- |
| `id` | Lower-case letters, digits, and dashes; unique in the file. An installed app becomes `index.<id>` in the library. |
| `name` | Also the item's folder name in an installer collection, so it must be a valid file name. |
| `publisher`, `summary`, `tags` | Shown on the Browse page and searched. |
| `homepage` | Optional https address. |
| `kind` | Optional override of the index's `kind`. |
| `source` | Where the latest download comes from: `github`, `url`, `html` (a CSS selector over a web page), or `json` (an API). See [Sources](../docs/MANIFEST.md#sources). |
| `asset` | For `github`: the release asset, with `{version}`, `{tag}`, `{rid}`, and `*`. For example, `PowerToysUserSetup-*-x64.exe`. |
| `executable` | Required for apps: the program to launch inside the download, found at any depth; `*` allowed. For a bare `.exe` download, the name it is installed as. |
| `elevated` | Apps only: `true` when the program asks for administrator rights at start. |
| `notes` | Shown before an installer runs, such as which hardware a driver is for. |

## Rules Multitool enforces

- An app must be a `.zip` or a bare `.exe`.
- **Run once** starts only `.exe` and `.msi` files, and only when the file really is a Windows program or installer package. A zip, script, or web page is refused.
- GitHub downloads must match the SHA-256 that GitHub publishes. Plain links, web pages, and APIs rarely publish one. Multitool computes the SHA-256 itself, and the review says so before anything runs.
- The installer is hashed again just before it starts. If it changed after the review, it is not run.
- An item that fails these checks is left out of Browse, and the index's entry under **Indexes** says why. The other items in the file still show.
