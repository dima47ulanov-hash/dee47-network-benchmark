# Stable and Beta releases

One release version is defined in `Directory.Build.props`. Change it and `CHANGELOG.md` together in a PR. Stable uses a SemVer release such as `0.1.1`, and Beta uses a newer SemVer pre-release such as `0.1.2-beta.1`.

1. Merge after **Windows verification** passes. Create and push a matching annotated tag `v<version>` on the merged commit.
2. The **Windows release** workflow checks the tag and main ancestry, runs local network and verification tests, builds the installer, portable ZIP and Velopack package, hashes assets and smoke-tests the desktop. To rerun an unpublished release, dispatch from `main` and supply the existing tag. When a prior verified same-channel full package is available, Velopack uses it as a delta baseline.
3. The protected `windows-release` environment supplies the PKCS#8 signing key as `DEE47_SIGNING_KEY`. The output is signed metadata, then a GitHub Release and a channel update on the `update-feeds` release. Ordinary main commits and fork pull requests use CI with read-only permissions and receive no release secret.
4. The VM's timer pulls each signed channel. It verifies files before moving the complete version directory and atomically replacing channel metadata. HTTPS feeds use revalidation. Version files are immutable. GitHub retains older tagged releases.
5. Check the tagged GitHub asset downloads and `/windows-benchmark/feed/<channel>.json` on dee47.ru. A disabled **Update** button on a directly built executable is expected because it has no Velopack install layout.

The feed-refresh workflow re-signs policies before expiry without changing assets. A missed series of scheduled runs can cause the app to stop offering updates until a new current signed policy arrives. If GitHub disables scheduled runs or an upload briefly returns 404, run the workflow manually on main. If a tag's release was published but the feed upload failed, upload its original signed channel envelope after verifying release assets and serial order.

## Withdraw and recover

Run **Refresh signed release metadata** on main with the affected channel and **withdraw** enabled. Verify the signed withdrawal at both endpoints. Already-running application instances recheck the signed policy before applying a downloaded update. Existing installed versions remain installed. Correct the problem and ship a higher version. Removing an exposed asset from old downloads requires a separate maintenance decision, including immutable GitHub releases and web cache behavior.

## Keys and Authenticode

The public key in `release/public-key.der` is part of the application trust root. Keep the private key in the GitHub environment secret or an approved offline signer. Never store it on a web server. Key rotation requires a planned migration while the old key is trusted.

Separate update signatures authenticate policy and package bytes once users trust the installed application. A Windows Authenticode certificate, when available, can be passed via `-AuthenticodeThumbprint` to the packaging script. Without it, SmartScreen may show a reputation or unknown publisher warning. Publish signed hashes with the release and leave OS protections enabled.

## Site and feedback

Back up and verify the site and nginx configuration before changes. Install the mirror, feedback, and throughput services and the timer from `deploy/` under separate non-login system accounts. Keep binaries and the verification key root-owned. The mirror account owns the dedicated release directory only. Bind feedback and upload to loopback and expose only their nginx paths. Throughput files have a fixed 12 MiB size. nginx limits per-address and aggregate concurrency, request rates and download speed. The feedback policy keeps up to 500 pending reports under `/var/lib/dee47-windows-feedback/pending`. An operator reviews and handles each report privately. Set `DEE47_TELEGRAM_BOT` and `DEE47_TELEGRAM_CHAT` in the root-managed environment file to enable notifications. Messages carry the report kind and ID only.

Site display uses the existing language and theme settings. The Stable channel metadata supplies version, original release date and asset links. Preserve a checked backup of the existing page and nginx include before deploying a replacement.
