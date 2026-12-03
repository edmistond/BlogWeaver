# BlogWeaver

A private writing desk for an Astro blog: draft, revise and tag posts here, then export the
markdown file into the blog's git checkout and commit it yourself.

Built with .NET 11, Blazor (Interactive Server), SQLite and [Fisher](https://fisher.jasperfx.net/).

## Run

```bash
dotnet run --project src/BlogWeaver --launch-profile http
```

Then open <http://localhost:5257>.

## Settings

Machine-specific paths live in `src/BlogWeaver/appsettings.Local.json`, which is ignored by git so
they never end up in the repository. Create it from the example before the first run:

```sh
cp src/BlogWeaver/appsettings.Local.example.json src/BlogWeaver/appsettings.Local.json
```


| Key | Meaning |
| --- | --- |
| `Storage:DataDir` | Folder for the database and its backups. Required. `~` means your home folder. |
| `Storage:BackupsToKeep` | How many daily database copies to keep. |
| `Blog:RepoRoot` | The blog's git checkout. |
| `Blog:ContentDir` | Posts folder inside the checkout. |

Each machine has its own `appsettings.Local.json`. Settings that are not machine-specific, such as
`Storage:BackupsToKeep`, have defaults in `src/BlogWeaver/appsettings.json`. Environment variables
work too, for example `BLOGWEAVER_Storage__DataDir`.

Moving to another machine: copy `blogweaver.db` from the data folder while the app is stopped.

## How it works

- **Drafts** are Fisher documents in SQLite. Edits autosave about a second and a half after you
  stop typing. The browser also keeps the latest text locally until the server confirms it, so a
  dropped connection does not lose work.
- **History**: a version is kept at most every 10 minutes while you write, and before every
  export, re-import and restore. Automatic versions older than 30 days are thinned to one a day.
- **Import** reads a post from the blog into a draft. **Export** writes it back. A post that is
  imported and exported without edits is byte-for-byte identical; when you change one frontmatter
  field only that line changes, and keys BlogWeaver does not know about are left alone.
- **Duplicate** (drafts list or the Details panel) makes an independent copy to rework. The copy
  has "(copy)" added to its title, is not linked to any file, and starts its own history.
- **File status** on each draft compares it with its file, so edits made directly in the repo
  show up as "File changed" instead of being silently overwritten.
- **Backups**: the database is copied into `backups/` in the data folder once a day while the app
  runs. Unexported drafts exist nowhere else.
- **Preview** is rendered by Markdig, not Astro, so it is close to the published page but not
  identical.

## Layout

- `src/BlogWeaver/Posts` – frontmatter parsing and rendering, slugs, line diff.
- `src/BlogWeaver/Services` – draft storage, blog repo access, backups.
- `src/BlogWeaver/Components` – pages and shared components.
- `editor/` – source for the CodeMirror bundle. The built file is committed at
  `src/BlogWeaver/wwwroot/editor/editor.js`; rebuild with `npm install && npm run build` in
  `editor/` only when changing the editor.
  The build also copies Harper's WebAssembly binary (about 20 MB) to
  `src/BlogWeaver/wwwroot/editor/harper.wasm`. Proofreading in the editor needs that file; without
  it the editor still works and falls back to the browser's spellcheck. Words accepted with
  "Add to dictionary" are stored in the database and managed on the Dictionary page.
- `tests/BlogWeaver.Tests` – run with `dotnet test`. Set `BLOGWEAVER_TEST_POSTS` to a posts folder
  to check that every real post round-trips unchanged.

## Not built yet

- **Authentication.** The app assumes a private network. All reads and writes go through the
  Blazor circuit and there are no standalone API endpoints, so adding it later is
  `AddAuthentication`/`AddAuthorization` plus `RequireAuthorization()` on `MapRazorComponents`
  in `Program.cs`.
- **Editorial feedback from an agent.** `IEditorialReviewer` and the `EditorialFeedback` document
  type mark where it will plug in.
- **Turning proofreading rules off.** "Ignore" only dismisses one flag in one post. Harper names
  the rule behind each flag (`organizedLints`, e.g. `UseTitleCase`) and `setLintConfig` switches a
  rule off, so the plan is: "Turn off this rule" app-wide (stored in the database, with a page to
  switch rules back on) and per post (stored on the draft, listed in Details), plus a per-post
  "on" override for a rule that is off app-wide. The tooltip will need a "More…" row for the
  less common actions.
- Images, git commit and push from the app, and a phone layout.
