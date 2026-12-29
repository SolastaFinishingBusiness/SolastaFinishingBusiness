# Finishing Business repository instructions

Read [CONTRIBUTING.md](CONTRIBUTING.md) before making changes. It covers the branch workflow,
compatibility, [multiplayer testing](CONTRIBUTING.md#testing-multiplayer) and PR requirements.

## Before editing

- Check the branch, working tree and relevant issue. Start new work from the latest `develop`
  on a dedicated branch. Preserve unrelated changes and existing contributor attribution.
- For a bug, trace the cause through the affected code, game behaviour or logs. Explain what
  the player would encounter and how the change addresses it. Distinguish hypotheses from
  reproduced failures.

## Implementation

- Follow the surrounding conventions and [editor settings](SolastaUnfinishedBusiness/.editorconfig).
  Explain non-obvious gameplay effects, ordering, ownership and assumptions in source comments.
- Preserve compatibility with saves, characters and existing installations. Check for missing
  data during character progression and changes to collections while they are being iterated.
- Consider multiplayer determinism. Check random draws, object ID allocation, iteration order,
  local settings and timing. Apply shared gameplay changes through the host's Save workflow.
- Keep temporary diagnostics out of the finished change and development tools out of releases.
  Add a branch-specific changelog entry for player-facing changes.

## Verification and handoff

- Follow the [build instructions](README.md#how-to-compile). Prefer checks that exercise the
  changed behaviour. Identify the build, commands, observed results and any failures.
- For multiplayer, a real session can replace a [solo online room](CONTRIBUTING.md#hosting-a-solo-multiplayer-game).
  A solo host cannot verify remote clients.
- Contributors can submit partially tested or untested PRs. Explicitly list each skipped case
  or state that no testing was performed. Never describe a code review as a runtime test.
- Use the [PR template](.github/pull_request_template.md) and target `develop`. Keep evidence
  current and free of private data. Leave merging and releases to authorized maintainers.
