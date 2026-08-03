---
name: park
description: Park a tiny future-work note on the issue tracker without breaking flow. Use when the user says "park this", "note this for later", "add to the todo list", or drops a small "we should eventually…" thought they aren't ready to tackle now.
---

# Park a note

Capture a small "address later" thought as a GitHub issue and get back to whatever
was happening. This is a parking lot, not a spec — resist expanding the note into
a plan, and do not start working on the parked item.

1. **The note is ARGUMENTS.** If ARGUMENTS is empty, park the thought in the user's
   last message. If it's still unclear what to park, ask.
2. **Title**: distill the note into a short imperative title.
3. **Body**: the user's note, lightly cleaned but with nothing dropped, plus only the
   session context a future reader needs to pick it up cold — file paths, issue
   numbers, `docs/api-recon.md` caveat numbers, error messages. Under ~10 lines.
   Open with `Parking-lot note — not ready to tackle yet.` so triage knows its shape.
4. **File it** per `docs/agents/issue-tracker.md`:
   `gh issue create --title "…" --label needs-triage --body "…"`
   (`needs-triage` is the canonical intake label — see `docs/agents/triage-labels.md`.)
5. **Reply with the issue URL** and a one-line confirmation, nothing more.
