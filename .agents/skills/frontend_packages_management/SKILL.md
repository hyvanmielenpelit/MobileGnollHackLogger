---
name: frontend_packages_management
description: Guidelines for managing and updating front-end web packages (libman, npm, and manually vendored libraries) in the MobileGnollHackLogger and Overseer projects. Covers Bootstrap, jQuery, and wwwroot/lib dependencies.
---

# Front-End Packages Management

The MobileGnollHackLogger project relies on a combination of Library Manager (`libman.json`) and manual downloads to manage front-end web packages located in `wwwroot/lib/`. 

## 1. Library Manager (`libman`)
We use `libman` to manage the following standard dependencies from `cdnjs`:
- **Twitter Bootstrap** (`bootstrap`)
- **Bootstrap Icons** (`bootstrap-icons`)
- **jQuery** (`jquery`)
- **jQuery Validation** (`jquery-validate`)
- **jQuery Validation Unobtrusive** (`jquery-validation-unobtrusive`)

### Updating `libman` Packages
To update these packages:
1. Open `MobileGnollHackLogger/libman.json`.
2. Update the version string in the `"library"` field to the latest available version on `cdnjs`.
3. Verify that the `"files"` array still correctly lists the minified JS/CSS and font files required by the project. The `"files"` array ensures we only download the files we actually use, rather than syncing thousands of unused source maps, SCSS files, localization variants, or SVG icons.
4. Run the following command from the `MobileGnollHackLogger` project root to restore the files:
   ```bash
   dotnet tool install -g Microsoft.Web.LibraryManager.Cli
   libman restore
   ```

## 2. DataTables
DataTables is managed via **manual download** from the official CDN (https://cdn.datatables.net/). We use **DataTables 3.x** and strictly avoid legacy combined bundles (`datatables.min.js`).

### Updating DataTables
To update DataTables to a newer version:
1. Define the target version (e.g., `3.0.x`).
2. Run PowerShell commands to download the separated core JS/CSS and Bootstrap 5 styling integration directly into `wwwroot/lib/datatables/`:
   ```powershell
   Invoke-WebRequest -Uri "https://cdn.datatables.net/<VERSION>/js/dataTables.min.js" -OutFile "wwwroot/lib/datatables/js/dataTables.min.js"
   Invoke-WebRequest -Uri "https://cdn.datatables.net/<VERSION>/js/dataTables.bootstrap5.min.js" -OutFile "wwwroot/lib/datatables/js/dataTables.bootstrap5.min.js"
   Invoke-WebRequest -Uri "https://cdn.datatables.net/<VERSION>/css/dataTables.bootstrap5.min.css" -OutFile "wwwroot/lib/datatables/css/dataTables.bootstrap5.min.css"
   ```

### DataTables Conventions
- **VanillaJS Initialization:** Always initialize DataTables using the `new DataTable(element, options)` constructor, rather than the legacy jQuery `$(...).dataTable()` wrapper.
- **CSS Overrides:** Custom DataTables styling overrides are located in `wwwroot/css/site2.scss` (around line 738). When updating DataTables, ensure you are overriding the modern `dt-*` classes (e.g., `.dt-container`, `.dt-search`, `.dt-paging`), rather than legacy `dataTables_*` classes.
- **SCSS Compilation:** If you modify `site2.scss`, you MUST recompile it using `npx sass` (refer to the `scss_compilation` skill).

## 3. Overseer Angular Client (`npm`)

`Overseer/ClientApp/` is an ordinary npm project; runtime libraries go under `dependencies` and
build-time ones under `devDependencies`, both pinned by `package-lock.json`. Install from
`Overseer/ClientApp/`, never from the repository root, and never hardcode a version in a skill or a
plan -- `package.json` is the source of truth.

### Notable Runtime Dependencies
- **`write-excel-file`** -- the `.xlsx` encoder behind the Admin GnollBench cross-model
  comparison's table export. Browser-first, MIT, one runtime dependency (`fflate`), and it returns a
  `Blob` when called without `fileName`, which is what the export pipeline needs. It is reached
  through a **dynamic `await import('write-excel-file')`** inside the encoder alone, so it lands in
  a lazy chunk and the admin bundle pays for it on first use rather than on load. It was chosen over
  `xlsx` (the npm SheetJS Community build is frozen at 0.18.5 with unpatched prototype-pollution and
  ReDoS advisories; current builds ship only from the vendor's own registry, which this project does
  not use), `exceljs` (Node-first, 21 MB unpacked, nine transitive dependencies needing browser
  polyfills) and `xlsx-populate` (15 MB, `lodash` and `jszip`).
- **`pdfjs-dist`** -- Mozilla's PDF renderer (pdf.js), behind the shared in-app PDF viewer
  (`app-pdf-viewer-dialog`) that shows a run's AI-written reports. It is reached **only** through the
  dynamic `import()`s in `shared/pdf-viewer/pdfjs-loader.ts` (the display module, then
  `pdfjs-dist/web/pdf_viewer.mjs`), so it lands in lazy chunks and never in the initial bundle; specs
  replace the loader through the `PDFJS_LOADER` token, so specs never load pdf.js. Its worker,
  `build/pdf.worker.min.mjs`, is copied as an asset by `angular.json` to `/pdfjs/`, a same-origin
  file the CSP already allows. The viewer's stylesheet carries a **scoped subset** of the package's
  `web/pdf_viewer.css` (the page, canvas wrapper and text layer, under `.pdfv`) rather than the whole
  sheet: that is about 124 kB minified, over the component style budget, and it sets global `:root`
  rules and ships the annotation-editor UI with its images. On an upgrade, compare that subset with
  the new sheet. The modern build needs current browsers, since it uses very recent JavaScript
  built-ins; if older browsers must be supported, `pdfjs-dist/legacy/…` is the fallback build. It was
  chosen over the browser's own PDF viewer in an `<iframe>` (the CSP forbids framing a `blob:` URL -- it
  would need `frame-src blob:` -- and phones do not render a PDF inline in a frame) and over Angular
  wrapper packages around pdf.js (they bundle a full viewer UI of their own and fight the
  application's styling).
- **`@angular/cdk`** -- declared only because `ng2-charts` peers it; the client imports nothing from
  it. It is part of the Angular framework set, so its range moves with `@angular/core` and the
  others, to the same version.

### Build Tools
- **The Sentry CLI** is the `sentry` devDependency, run as the `sentry` command through `npx`: the
  Release publish's `sourcemap inject` step (`Overseer/Overseer.csproj`) and the
  `overseer_sentry_sourcemaps_upload` skill's upload. `@sentry/cli` from version 4 on is a
  deprecated alias of the same program; do not reinstall it. The CLI always runs with
  `SENTRY_CLI_NO_TELEMETRY=1`, since it otherwise reports its usage to Sentry.

### Upgrading
- **The Angular set** (`@angular/*`, including `@angular/cdk`, `@angular/build` and
  `@angular/cli`): edit the ranges in `package.json`, then `npm update`. `npm install <pkg>@<ver>`
  fails with `ERESOLVE`, because the framework packages pin their siblings exactly.
- **A Sentry SDK major** (`@sentry/angular`): before taking it, read its migration guide for any
  change to what the SDK collects (IP addresses, headers, cookies, bodies, stack traces), and record
  the decision in `docs/overseer/sentry-logging-architecture.md` § 2.1, which lists what the client
  sends. Keep `docs/overseer/data-privacy-framework.md` § 3.8 consistent with it.

### Held-back Upgrades
`npm outdated` will keep listing these; do not force them.
- **`typescript`** -- gated by the Angular compiler's peer range, not by us. Read it with
  `npm view @angular/compiler-cli@<installed version> peerDependencies` and stay inside it.
- **`vitest` and `@vitest/browser-playwright` majors** -- gated by the installed
  `@angular/build`'s `peerDependencies.vitest`; read it with `npm view @angular/build@<installed
  version> peerDependencies` and move both packages together, to the same version.
- **`jquery` 4** (the website's libman library, not npm) -- `jquery-validation-unobtrusive` (newest
  release 4.0.0) calls `$.isFunction` and `$.parseJSON`, which jQuery 4 removed, so client-side
  validation on the Identity pages would break. jQuery stays on 3.x until that library supports 4.
- Never run `npm audit fix --force`: it applies breaking majors, including the ones above.
