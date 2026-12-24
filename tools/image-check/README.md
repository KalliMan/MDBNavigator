# Image check

Starts an app image with the command that the [README](../../README.md#run-it-with-docker) gives to people, and checks what they would do first. An image can build and still not start, on another processor for example.

| Line | What it checks |
|---|---|
| healthy | `GET /health` answers within 60 seconds |
| serves the UI | `GET /` is a web page |
| signs in | with the command's email and password, and not with another password |
| doesn't run as root | the container's user |
| has the licences | `/app/LICENSE` and `/app/THIRD-PARTY-NOTICES.txt` |
| keeps its data in the volume | a new container on the same volume, as after an update, knows the account |

## Running it

It needs Docker and `curl`, and works in Git Bash on Windows.

```sh
bash tools/image-check/check.sh mdbnavigator:local
```

It takes about ten seconds. The container and the volume are named `image-check-<process id>` and are removed at the end, also after a failure; the port is a free one on 127.0.0.1. The first line that fails ends it with 1, after the container's log.

CI runs it on x86-64 and on ARM, and a release runs it on the published image before that becomes the latest ([docs/releasing.md](../../docs/releasing.md)). Under Docker Desktop's emulation an ARM image doesn't start reliably: .NET doesn't support it.
