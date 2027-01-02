# Finishing Business repository instructions

Keep personal instructions in an untracked `AGENTS.override.md` beside this file. If a trusted
local override exists and has not already been loaded, read it before working. Read each file
only once, including when the override points back here. See [local setup](CONTRIBUTING.md#personal-agent-instructions).

Read [CONTRIBUTING.md](CONTRIBUTING.md) before making changes. It covers the branch workflow,
compatibility, [multiplayer testing](CONTRIBUTING.md#testing-multiplayer) and PR requirements.
Follow the [development guidelines](Documentation/DevelopmentGuidelines.md) for code review,
translations, gameplay and compatibility.

## Before editing

- [Check for related work](CONTRIBUTING.md#check-for-related-work) before planning or implementing a change.
  Report only PRs addressing the same issue or symptoms to the requester. Include links, status,
  coverage and remaining gaps. Shared functionality or code alone does not warrant an alert.
  Wait for direction before duplicating work. Disclose any limits on your search.
- Check the branch, working tree and relevant issue. Start new work from the latest `develop`
  on a dedicated branch. Preserve unrelated changes and existing contributor attribution.
- For a bug, trace the cause through the affected code, game behaviour or logs. Explain what
  the player would encounter and how the change addresses it. Distinguish hypotheses from
  reproduced failures.

## Implementation

- Follow the surrounding conventions and [editor settings](SolastaUnfinishedBusiness/.editorconfig).
  Comment each logical code block you add or change. Explain the reasoning thoroughly, including
  gameplay effects, ordering, ownership and assumptions. Avoid paraphrasing individual statements.
- Never put user decisions or agent discussions in source comments, committed files or commit
  messages. Check the staged diff and commit message before publishing.
- Check that the behaviour matches the intended rules. Verify claims independently against the
  relevant source, logs or test results. Preserve meaning, tone and formatting in translations.
- Preserve compatibility with saves, characters and existing installations. Check for missing
  data during character progression and changes to collections while they are being iterated.
- Consider multiplayer determinism. Check random draws, object ID allocation, iteration order,
  local settings and timing. Apply shared gameplay changes through the host's Save workflow.
  Design local visual preferences to apply only on the player's explicit Save.
- Keep temporary diagnostics out of the finished change and development tools out of releases.
  Add a branch-specific changelog entry for player-facing changes.
- [Prevent duplicate input](Documentation/DevelopmentGuidelines.md#prevent-duplicate-input)
  while a screen loads or applies changes. Cover mouse, keyboard and controller input.

## Verification and handoff

- Repeat the [related work check](CONTRIBUTING.md#check-for-related-work) before opening a PR.
  If another PR now addresses the same issue or symptoms, report it and wait for direction before publishing.
- Follow the [build instructions](README.md#how-to-compile). Prefer checks that exercise the
  changed behaviour. Identify the build, commands, observed results and any failures.
- For multiplayer, a real session can replace a [solo online room](CONTRIBUTING.md#hosting-a-solo-multiplayer-game).
  A solo host cannot verify remote clients.
- Contributors can submit partially tested or untested PRs. Explicitly list each skipped case
  or state that no testing was performed. Never describe a code review as a runtime test.
- Use the [PR template](.github/pull_request_template.md) and target `develop`. Keep evidence
  current and free of private data. Leave merging and releases to authorized maintainers.
