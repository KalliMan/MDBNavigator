# Releasing

A release publishes the app's Docker image, `ghcr.io/kalliman/mdbnavigator`, for x86-64 and ARM. It starts with a version tag that the owner pushes; nothing else publishes anything.

## Making a release

1. `master` is pushed, and CI is green.
2. Choose the number, `major.minor.patch`: patch for fixes, minor for new features, major when people must change something in their setup.
3. Tag and push:

   ```sh
   git tag v1.0.0
   git push origin v1.0.0
   ```

4. Watch the workflow **Release** on GitHub. It takes as long as CI and a few minutes more.

A tag such as `v1.1.0-beta.1` publishes a version to try: only under its own name, never as `latest`.

The image contains Oracle's .NET driver, whose licence asks whoever passes it on to keep to Oracle's export rules. Publishing the image passes the driver on, so read its licence again before a release with another version of it ([why and on what conditions](specs/oracle.md#the-owners), decision 3). `docker build --build-arg INCLUDE_ORACLE=false` makes an image without it.

## What the workflow does

`.github/workflows/release.yml`, one job after the other:

| Job | What it does |
|---|---|
| `ci` | Everything that CI does |
| `publish` | Checks the tag (its form, and that it is on `master`), then builds and publishes the image under its full version |
| `check` | Starts the published image on x86-64 and on ARM, and signs in ([tools/image-check](../tools/image-check/README.md)) |
| `finish` | Moves `1.0` and `latest` to it, and makes the page under Releases, with the merged pull requests as its text |

## The first release

Look at the package's page once: github.com → your profile → Packages → `mdbnavigator`. If it says Private, open Package settings → Change visibility → Public. GitHub doesn't let a public package become private again. Then try `docker run` with the published image on a machine that isn't signed in to GitHub. Until then the README and the website (`website/src/components/RunItYourself.tsx`) tell people to build the app themselves; when it works, put the command with the published image there.

## When a job fails

- **`ci`, or a runner that broke:** nothing was published. Run the failed jobs again.
- **`publish` says the version exists already:** a version never changes once it is out. Make a new one.
- **`check`:** the version is published, but `latest` still names the one before. Run the job again if it was the runner; otherwise fix it and release the next patch version.
- **The tag was wrong** and nothing was published: `git push --delete origin v1.0.0`, `git tag -d v1.0.0`, and tag again.

## When to release without new features

The published image keeps the .NET and the system packages it was built with. Release a patch version when a security fix in one of them, or in a package of the app, matters to people who run it. The demo's server doesn't use this image: it builds its own every week ([hosting.md](hosting.md)).

There are no older lines: `latest` always goes to the version that was released last. A fix for `1.0` after `1.1` is out would move it back.
