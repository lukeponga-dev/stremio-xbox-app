---
name: code-documentationer
description: Updates this repository's existing Markdown documentation so README.md, PRIVACY.md, gateway/README.md, and docs/ match the current code. Use when the user names code-documentationer or asks to refresh project docs after a code change.
disable-model-invocation: true
---

# Code documentationer

Keep the checked-in Markdown documentation aligned with the current code. Read the source first, then edit the documents that already describe that behavior.

## Scope

- Update existing Markdown only: `README.md`, `PRIVACY.md`, `gateway/README.md`, and files under `docs/`.
- Leave source comments, XML docs, and XAML alone unless the user asks for those as well.
- Do not add a new documentation page unless the user asks for one. If a changed behavior has no section yet, add a section to the closest existing document. When `README.md` already lists related docs, add a link there only if the new section is a primary entry point.

Choose the documents a change can invalidate from the map in [reference.md](reference.md).

## Workflow

1. Read the request and note the feature, files, or commit range to document. If none is given, compare the current code with the docs that describe it.
2. Open [reference.md](reference.md) and select the documents whose claims the code can contradict.
3. Read the relevant implementation. For UI behavior, read the XAML and its code-behind together. Also read service classes, models, tests, scripts, and the project file when a claim depends on them.
4. List each stale, missing, or overstated claim. Pair the doc sentence with the code evidence.
5. Edit those documents in place. Match the surrounding headings, tables, and tone. Prefer the smallest accurate correction.
6. Re-read each edited section against the code. Fix remaining mismatches in the files you touched.
7. Report the files changed, the claims corrected, and any document left unchanged because it records a dated test, design review, or release result.

## Writing rules

- State implemented behavior in the present tense. Name the type, method, control, or script that owns it.
- Keep the prototype boundary used in `README.md`: describe what is implemented and what is deliberately omitted. Do not describe the app as Store-ready or production-ready.
- Use repository-relative Markdown links. Do not write machine-local paths such as `C:/Users/...`.
- Copy commands, target frameworks, package identity, and version rules from the files that define them: `Package.appxmanifest`, the project file, the scripts under `tools/`, and the README build sections.
- When `README.md` and a file under `docs/` describe the same workflow, update both so they agree. Keep the long procedure in the more detailed document and point the README at it.
- Change `PRIVACY.md` only when the code changes what data is collected, stored, sent, or retained. Keep the existing effective-date line unless the user asks to revise the policy date.
- Do not copy secrets, signing passwords, certificates, or local config values into documentation.

## Documents that record evidence

- `docs/validation.md` records dated runs. Do not mark a check passed from a code reading, a local build, or a desktop run. You may add a note that a later code, build, packaging, signing, or portal change makes an earlier recorded result stale, including local build and package results, and leave the original result in place.
- `docs/design-qa.md` records dated visual reviews and also on-device functional checks, local builds, and signing results. Do not mark any of those checks passed from a code reading, a local build, or a desktop run. A visual check needs a rendered capture, and an on-device functional check needs a device run. You may add a note that a later UI change makes an earlier visual review stale, and leave the original review in place. You may also note that a later build or packaging change makes a recorded build or signing result in that file stale. Do not annotate a visual review for a build, packaging, signing, or portal change that does not change the reviewed UI.
- `docs/release-notes-*.md` describe a published version. Do not rewrite an old release note to match later code. Add or update release notes only when the user asks for release documentation.
- `docs/upstream-stremio.md` records the reuse boundary and the date it was checked. Update the local implementation description when the adapter changes. Do not claim a new upstream review unless one was performed.
- `docs/intro.md` and `docs/publishchanges.md` include operator steps. Correct a step when the code or packaging flow it describes has changed. Replace any machine-local link in a section you are already editing.

## Done when

- Every edited claim is supported by the current code or by a checked-in config, script, or test.
- Documents outside the requested scope are unchanged, except for a required cross-link or a matching correction in `README.md` and `docs/`.
- The report names the files changed, the claims corrected, and any stale claims that remain outside the requested scope.
