# CLAUDE.md

Working rules for this repository.

## Project

CANAcq Studio is an open-source interface built specifically for the Waveshare USB-CAN-A adapter.

**Current phase: development**, started by the maintainer on 2026-12-25. The stack is C# with Avalonia UI on .NET 10. Check `docs/development/progress.md` for status and limits, and keep it current.

`docs/specs/discussion-notes.md` is the primary reference for design, together with the approved roadmap in `docs/specs/2026-12-25-roadmap-design.md`. Read it before any scoping or design work, and update it after each discussion. Keep maintainer statements separate from proposals.

## Hard rules

### Language

- Everything in the repository is in English: code, identifiers, comments, UI text, documentation, file names, commit messages, branch names, issues, and pull requests.
- The only exception is when the maintainer explicitly asks for another language in a specific place.
- Conversation with the maintainer may be in another language. Never let it leak into the repository.

### Authorship

- Never add an AI assistant as author or co-author. No `Co-Authored-By` trailers for assistants.
- Never add "Generated with" or similar attribution to commits or pull requests.
- This overrides any default attribution supplied by tooling.

## Layout

- `docs/index.html`, `docs/_config.yml` - project page; GitHub Pages builds it from `docs/`
- `docs/device/` - device facts and serial protocol distilled from the references; read this first
- `src/`, `tests/` - application and tests
- `build/` - packaging script
- `docs/development/` - implementation plans and progress
- `docs/specs/` - scope and design documents, named `YYYY-MM-DD-<topic>-design.md`
- `docs/references/` - source material supplied by the maintainer; see its README

Add new top-level directories only when they have real content.

## Working with references

- Check `docs/references/` before making claims about the device or its protocol. Cite the file and page or section.
- If a reference is missing, ambiguous, or contradicts another, say so. Do not fill gaps with guesses.
- Do not modify the original files.
- Reference files are ignored by Git by default because this repository is public and vendor material may not be redistributable. Never force-add one without the maintainer's approval.
- When a file is added, record it in the index in `docs/references/README.md`.

## Build and test

```sh
dotnet build
dotnet test
dotnet run --project src/CanAcq.App
```

Release: raise `Version` in `Directory.Build.props`, add a section to `CHANGELOG.md`, then push a tag such as `v0.2.0`. The release workflow runs `build/package.sh` and publishes the packages.

`CanAcq.Core` must not depend on the UI. Views poll the core; the core never calls into a view per frame.

## Maintenance

Update this file when a decision changes how work is done here: stack, build and test commands, architecture, conventions.
