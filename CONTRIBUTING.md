# Contributing

Thank you for helping. Bug reports, translation fixes and small, focused pull
requests are the most useful.

## Before you open a pull request

- Open an issue first for anything larger than a bug fix, so we can agree on it.
- Run the tests that cover your change: `dotnet test tests/DevStorage.Tests --filter <Name>`.
- Keep wording plain and honest: never call a removal "safe", "guaranteed" or
  "100%"; say what can be put back and how.
- Decisions about what may be removed are made by tested rules, never by an AI model.
- New user-facing text goes into all 30 files in `src/DevStorage.App/Localization`.

## Contributor agreement

By submitting a contribution you confirm that you wrote it (or have the right to
submit it), and you grant the Sparewise developer a perpetual, worldwide,
royalty-free license to use, change and relicense your contribution, including in
versions of Sparewise offered under other licenses. Your contribution is also
available to everyone under the GPL version 3, like the rest of the code.

Add this line to each commit message to confirm it:

    Signed-off-by: Your Name <your-email>