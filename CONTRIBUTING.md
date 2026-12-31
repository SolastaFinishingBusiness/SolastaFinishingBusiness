# Contributing to Finishing Business

We welcome fixes, features, translations, tests and documentation. You can submit a pull request for review even if you skipped some or all testing. [Describe the gaps](#reporting-tests) so reviewers know what still needs checking.

## Personal agent instructions

Keep private instructions and personal preferences in `AGENTS.override.md` at the repository root.
Git ignores both `AGENTS.override.md` and `CLAUDE.local.md`. Never force-add either file
or paste private instructions into a commit or PR.
Keep credentials out of agent instructions.

The shared `CLAUDE.md` imports `AGENTS.md`. To load your private override in Claude Code,
create `CLAUDE.local.md` beside it with just this line:

```text
@AGENTS.override.md
```

Codex selects the override in place of the public `AGENTS.md` in the same directory.
Include this line in your local override so the shared guidance still applies:

> Read the repository's AGENTS.md and CONTRIBUTING.md if you have not already read them.

If your agent does not discover the override automatically, point it to both files in its
local configuration or prompt. Agents reading this guide should read the public `AGENTS.md`
and any trusted local `AGENTS.override.md` once, skipping files already loaded.

## Check for related work

Before planning a change or writing code, search this fork's [issues](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/issues) and [pull requests](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/pulls?q=is%3Apr). Include open and draft PRs from all contributors, plus closed and merged PRs. Check every page of results.

Search titles, descriptions and linked issues by issue number and symptoms. Feature names and affected code can help you find candidates. Inspect likely matches and their diffs. Changes to the same feature or method alone do not require a duplicate-work alert.

Only flag a PR if it addresses the same issue or the same symptoms. Share the link, status, what it covers and what remains with the maintainer or person requesting the change. Agree on how to proceed before starting competing work. If you cannot complete the search, explain what you could not check before proceeding.

## Start a change

1. [Check for related work](#check-for-related-work). For a bug, describe how to reproduce it, what you expected and what happened. Identify the cause before proposing a fix. Label a workaround as such.
2. For a community report or a change from another fork, open a tracking issue here first. Link the original report or PR where public, explain how it applies here and credit the author. Track separate reports individually and cross-link them. We use `community` for player reports and `upstream` for work from other repositories.
3. Branch from the latest `develop` in this repository. Use a descriptive name such as `fix/spell-range`, `feature/extra-feats`, `test/save-loading`, `refactor/conditions`, `docs/build-guide` or `chore/update-tools`. Reserve `release/` for release work.
4. Follow the [build instructions](README.md#how-to-compile). Keep personal install paths and local build overrides out of Git.

## Writing the change

- Keep the change focused. Reference this fork's issue number in commits when one exists. Preserve other contributors' work and comments. Credit authors of code you adapt and retain authorship when bringing in commits.
- Follow the [mod's editor settings](SolastaUnfinishedBusiness/.editorconfig) and [development guidelines](Documentation/DevelopmentGuidelines.md). Thoroughly explain the reasoning behind each logical code block in source comments. Keep user decisions and agent discussions out of comments, committed files and commit messages.
- Check existing saves, characters and installs. Keep the `SolastaUnfinishedBusiness` mod ID, folder and DLL name stable. Flag any compatibility risks in the PR.
- Consider missing game data at different stages of character progression and avoid modifying collections during iteration. Remove temporary diagnostics and keep development tools out of release builds.
- For player-facing changes, add a file matching the branch under `unreleased/`, such as `unreleased/fix/spell-range.txt`. Use short `- ` bullets in player terms, with no version heading. Mention relevant in-game testing gaps in the last bullet. Leave version numbers and the consolidated changelog to the release process.
- [Prevent duplicate input](Documentation/DevelopmentGuidelines.md#prevent-duplicate-input) while a screen loads or applies changes. Check both rapid input and repeated choices after the screen is ready.

## Multiplayer behaviour

Assume everyone runs the same mod version. Consider multiplayer even for features that look local. Check that participants agree on game state, random rolls, object ID allocation and the order of operations. Watch for differences caused by frame timing, collection order or local preferences.

Gameplay edits take effect on **Save** in single player and for the host. Guests use the host's committed rules. During play, apply host changes through ordered multiplayer commands. Design visual preferences to apply only on the player's own **Save** and keep them local. See [settings and multiplayer](Documentation/DevelopmentGuidelines.md#settings-and-multiplayer) for existing exceptions and guest behaviour.

## Reporting tests

**Testing is encouraged. Disclosure is required.** You may mark a PR ready for review with partial testing or no testing. This applies to multiplayer checks too. Required CI checks and maintainer review still apply.

- **Tested** — identify the commit or build, steps or commands, expected behaviour and actual results, including failures. Verify the game loaded the intended build and check the game and mod logs for errors.
- **Partly tested** — name each relevant case you skipped. For example, “Confirmed the host's Save in a solo room. Guest receipt and rejoining were not tested.”
- **Untested** — write “I did not test this change.” If you only built it, say “Build passed. No tests run.” A blank section leaves reviewers guessing.

Use separate save slots, protect your existing saves and restore settings after testing. Include useful log excerpts or screenshots directly in the PR when available. Remove private information and use links reviewers can access.

### Testing multiplayer

For changes affecting online rooms, synchronized settings, commands or multiplayer UI, try the affected behaviour in **either a real multiplayer session or a solo online room**. A real session replaces the solo round. State which roles and scenarios you checked. Single player alone does not exercise the multiplayer path.

### Hosting a solo multiplayer game

1. Use a development build. Follow [How to compile](README.md#how-to-compile) and select **Debug Install**, or build with `-p:FbDevelopmentBuild=true`. The solo option is absent from release builds.
2. Before creating a room, press **Ctrl+F10**, open **Finishing Business → Multiplayer** and enable **Host the next multiplayer room alone**.
3. Close the mod menu and use Solasta's multiplayer host screen to create an online room. The mod makes it private, closed and limited to one player.
4. In the Unity Mod Manager log, look for `[SoloRoom] joined` followed by the room details and `-> active`. If the lobby stays on **Waiting for players**, leave it, check the toggle and host again.
5. Dismiss **Mods Detected** if shown. Choose **Ready**, then **Start Game**. Press Space at the prompt to proceed. Reproduce the case and check the results.
6. Leave the room when finished. Enable the option again before hosting another solo session.

A solo room exercises the host's multiplayer code. It cannot show whether another computer received a change or stayed synchronized. List any unverified guest behaviour in the PR.

## Submitting a pull request

- Repeat the [related work check](#check-for-related-work) just before opening your PR. If another PR now addresses the same issue or symptoms, agree on how to proceed before publishing.
- Target **`develop`**. In the [PR template](.github/pull_request_template.md), use `Issue: #123` or `Issues: #123, #456` when applicable. Avoid automatic closing keywords. Most issues stay open until release. Sub-issues close at merge.
- Explain the problem, resulting behaviour, gameplay differences, risks and test coverage in English. Keep the description current after revisions.
- Use a draft for work in progress. Resolve blocking findings and merge conflicts before requesting a merge. You only need to bring in newer `develop` commits when there is a conflict. Resolve it on your branch without rewriting shared history.
- Wait for maintainer approval and required checks. After the merge, remove your merged task branch. Maintainers handle releases and issue status updates.
