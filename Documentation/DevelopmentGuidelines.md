# Development guidelines

Use these conventions when designing and reviewing changes. See [Contributing](../CONTRIBUTING.md)
for the branch workflow, test disclosure and pull request requirements.
Keep personal rules in the ignored `AGENTS.override.md`. Agents should follow the
[local setup instructions](../CONTRIBUTING.md#personal-agent-instructions) before editing.

## Code quality and verification

### Explain each logical block

Write a nearby comment explaining why each logical block you add or change is needed. Describe
the intended effect and the assumptions that make the approach correct. Where relevant, explain
why the order matters, who owns the state, when it is cleared and what a guard prevents. A single
comment can cover several statements that serve one purpose.

For example, a comment above a guard that defers a settings change could say:

```csharp
// The open level-up screen already offered choices under the current rules.
// Wait until it closes so the hero keeps a consistent set of choices throughout the level-up.
```

Keep user decisions and agent discussions out of source comments, commit messages and all files
committed to Git, including generated files. Before committing, inspect the staged diff and message
for prompts, transcripts, approval notes and private instructions. Explain the technical reason
and observable behaviour in your own words.

### Check the meaning of the change

Trace the affected path from the player's action to the resulting game state. Check that the
implementation, rules text and visible outcome agree. For example, reducing damage to zero can
still leave an attack classified as a hit. Check what happens to effects triggered by that hit.
Consider cancellation, repeated use, missing data and different stages of character progression.

Verify claims from contributors, reviewers and tools independently. Inspect the relevant revision,
callers and evidence. Look for a case that would contradict the claim. Distinguish what you inferred
from code from what you observed in a running build. If you cannot verify a claim, say what remains
uncertain. [Disclose skipped tests](../CONTRIBUTING.md#reporting-tests) even when the build passes.

### Translate accurately

Preserve meaning, tone, names and mechanical details. Check values, units, conditions, targets and
durations against the source. Keep localization keys, placeholders and formatting tags intact.
Reorder placeholders as the language requires while preserving what each represents. Flag ambiguous
wording for review instead of silently changing the rule.

## Prevent duplicate input

While a screen loads or applies a change, disable all dropdowns, buttons and selections on that
screen, including Back and Next. For a shared operation, wait for the multiplayer result.
Guard the action itself so a mouse click, keyboard shortcut or controller command cannot submit
it twice. Discard repeated input instead of replaying it later.

Keep a separate confirmation or safe cancellation dialog usable while the screen behind it
stays locked. Only offer cancellation when the operation can safely stop.
On completion, failure or cancellation, refresh which controls are available under the current
rules. Keep unavailable choices disabled. A late response must not unlock a different screen
or a newer operation.

Check rapid input during the change and deliberate reselection after it finishes. For example,
switching from one class feature to another and back must remove the abandoned choice's temporary
grants and apply the selected benefit exactly once from that choice. Preserve other sources.

## Settings and multiplayer

- Keep edits pending until the player selects **Save**. Closing and reopening the menu retains
  the draft. Quitting without saving discards it. Menu navigation takes effect immediately.
- Apply the same Save rule to local visual preferences in single player and multiplayer. Keep
  them editable by each player and out of the host's synchronized settings. Some existing controls,
  including Asian text wrapping, still apply immediately and need a separate implementation change.
- The host publishes committed gameplay settings only. A joining guest receives the last committed
  values. Until the first host settings are applied, edits belong to the guest's own configuration.
  Once the host settings apply, make shared gameplay controls read-only for the guest. A launch
  already using host settings starts with those controls locked.
- Apply shared changes during play through ordered commands. Compare settings that require a
  restart against the values actually active at startup. Design for agreement before gameplay.
  The current mismatch prompt warns players and lets them defer the restart.
- Assume the same mod version on every computer. Players recreate the session after a disconnect.
  Handle disconnection safely. Multiplayer support is optional for utilities such as the Party
  Editor, item spawning, teleport shortcuts and custom encounters.

## Character progression

Update Hero is a planned workflow for rules changes that require correcting existing heroes.
At the next long rest, apply corrections automatically when no choices are needed. If the player
must choose, use the game's level-up selection pages and preserve the current build until the
correction is finished. Resolve pending corrections before Level Up or Level Down.

## Updates and compatibility

Rollback must leave the player's `Settings.xml` untouched. Treat completed backup copies as
intact. Preserve existing mod, character and save identifiers when adapting upstream code.

## Player-facing text and releases

- When writing descriptions of speed changes in cells, use the game's cell icon. Keep distances
  in feet in their original units.
- Write release notes in terms of what players see or can do. Multiplayer support is expected
  for ordinary gameplay features. Mention specific limitations where they matter.
- Maintainers use a patch version for fixes and refinements, including settings added as part of
  a fix, a minor version for standalone features and a major version for compatibility breaks.
  Leave version changes to the release process.
