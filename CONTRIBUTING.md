# Contributing to MDBNavigator

Thanks for your interest in contributing!

## Contributor License Agreement

Before your pull request can be merged, you need to sign the [Contributor License Agreement](CLA.md). You only need to do this once.

When you open your first pull request, a bot will comment with instructions. To sign, reply on the pull request with:

```
I have read the CLA Document and I hereby sign the CLA
```

If the check doesn't update, comment `recheck`.

## Pull requests

1. Fork the repository and create a branch from `master`.
2. Keep changes focused: one feature or fix per pull request.
3. Make sure the backend builds (`dotnet build`) and the UI builds and lints (`npm run build`, `npm run lint` in `mdb-navigator-ui`).
4. Describe what the change does and why.

## Recorded AI answers

The tests named `…RecordedConversionTests` convert twelve procedures, functions and views with real answers of the AI service, kept in `tests/MDBNavigator.API.Tests/Recordings`. They never call the service. When you change a prompt of Convert to… (`ConversionPrompts.cs`) or what goes into it, some fail and say so: their answers have to be recorded again.

That takes write access to this repository. In a pull request from a fork, leave those tests red and say so; the maintainer records them.

```sh
gh workflow run record-ai-answers.yml --ref <branch>      # -f which=all asks for all twelve again
gh run watch
gh run download <run id> -n ai-recordings -D ai-recordings      # not straight into the folder: gh overwrites no file
cp ai-recordings/* tests/MDBNavigator.API.Tests/Recordings/
rm -r ai-recordings
```

A run makes at most 15 calls. An answer that fails its test isn't among the recordings: it is in the artifact `ai-failed`, with the reason. Start the workflow again after the download was committed and pushed, and it asks only for what is still missing. Never edit a recording by hand.

## License

By contributing, you agree that your contributions are licensed under the [Apache License 2.0](LICENSE), as described in the [CLA](CLA.md).
