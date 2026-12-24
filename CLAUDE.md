# CLAUDE.md

Working rules for this repository.

## Project

CANAcq Studio is an open-source interface built specifically for the Waveshare USB-CAN-A adapter.

**Current phase: scoping.** Settle the project boundaries first, then design, then implement. The chosen stack is C# with Avalonia UI, starting on the .NET 9 SDK; see the discussion notes.

**Do not start development until the maintainer explicitly says so.** An approved design alone is not a signal to start.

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

- `docs/device/` - device facts and serial protocol distilled from the references; read this first
- `docs/specs/` - scope and design documents, named `YYYY-MM-DD-<topic>-design.md`
- `docs/references/` - source material supplied by the maintainer; see its README

Add new top-level directories only when they have real content.

## Working with references

- Check `docs/references/` before making claims about the device or its protocol. Cite the file and page or section.
- If a reference is missing, ambiguous, or contradicts another, say so. Do not fill gaps with guesses.
- Do not modify the original files.
- Reference files are ignored by Git by default because this repository is public and vendor material may not be redistributable. Never force-add one without the maintainer's approval.
- When a file is added, record it in the index in `docs/references/README.md`.

## Maintenance

Update this file when a decision changes how work is done here: stack, build and test commands, architecture, conventions.
