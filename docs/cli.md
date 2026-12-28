# Kyberware CLI

`kyberware` operates a Kyberware server through the control plane's REST API (`/api/v1`): links and their routing
rules, domains, apps and SDK keys, webhooks, statistics, abuse reports, workspaces and API keys. It runs on Windows,
Linux and macOS, and English is its only language.

- [Install](#install): download, verify, upgrade, uninstall, run from source
- [Verify the download](#verify-the-download): checksums and Sigstore bundles
- [Sign in](#sign-in): API keys and [single sign-on](#single-sign-on)
- [First steps](#first-steps): from an empty server to a working link
- [Profiles and credentials](#profiles-and-credentials): several servers, credential stores, environment variables
- [Commands](#commands): every command group with examples
- [Output formats and scripting](#output-formats-and-scripting), [Exit codes](#exit-codes),
  [Shell completion](#shell-completion), [Troubleshooting](#troubleshooting)

## Install

Every release attaches one archive per system:

| System | Archive |
|---|---|
| Windows x64 | `kyberware-cli-<version>-windows-x64.zip` |
| Windows Arm64 | `kyberware-cli-<version>-windows-arm64.zip` |
| Linux x64 | `kyberware-cli-<version>-linux-x64.tar.gz` |
| Linux Arm64 | `kyberware-cli-<version>-linux-arm64.tar.gz` |
| macOS Intel | `kyberware-cli-<version>-macos-x64.tar.gz` |
| macOS Apple silicon | `kyberware-cli-<version>-macos-arm64.tar.gz` |

- **What is inside:** one program, `kyberware` (`kyberware.exe` on Windows), with `LICENSE`, `NOTICE` and
  `THIRD-PARTY-NOTICES.txt`. A download is about 45 MB; the program unpacks to about 110–125 MB.
- **No .NET needed:** each program bundles the .NET runtime (the release notes name its version).
- **Supported systems:** the operating system versions .NET 11 supports
  ([list](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md)).
- **Linux:** needs glibc (Alpine and other musl-based systems are not supported yet) and OpenSSL (libssl) for
  HTTPS. The optional keyring needs `secret-tool` (Debian and Ubuntu: the package `libsecret-tools`).

**Linux and macOS** (bash or zsh). Set `os` to `linux` or `macos` and `arch` to `x64` or `arm64`, then download the
archive and its Sigstore bundle:

```sh
version=1.0.0-a3
os=linux
arch=x64
archive="kyberware-cli-$version-$os-$arch.tar.gz"
base="https://github.com/MAGORS-organisation/Kyberware.NET/releases/download/v$version"
curl -fsSLO "$base/$archive"
curl -fsSLO "$base/$archive.sigstore.json"
```

Check the archive as [Verify the download](#verify-the-download) shows, then unpack it and install the program:

```sh
tar -xzf "$archive"
sudo mkdir -p /usr/local/bin
sudo install -m 0755 "kyberware-cli-$version-$os-$arch/kyberware" /usr/local/bin/kyberware
kyberware --version
```

`sudo mkdir -p /usr/local/bin` is there because a new Apple silicon Mac may not have that folder yet. Without
`sudo`, install the program for yourself only:

```sh
mkdir -p ~/.local/bin
install -m 0755 "kyberware-cli-$version-$os-$arch/kyberware" ~/.local/bin/kyberware
```

`~/.local/bin` is not on `PATH` by default on macOS, and on Linux often only after a new login. Add it in your shell's
start file, then open a new terminal. In zsh, the default shell on macOS:

```sh
echo 'export PATH="$HOME/.local/bin:$PATH"' >> ~/.zshrc
```

In bash:

```sh
echo 'export PATH="$HOME/.local/bin:$PATH"' >> ~/.bashrc
```

**Windows** (Windows PowerShell 5.1 or PowerShell 7). Set `$arch` to `x64` or `arm64`. The program goes to
`%LOCALAPPDATA%\Programs\Kyberware`, a folder that stays the same across upgrades:

```powershell
$version = '1.0.0-a3'
$arch = 'x64'
$archive = "kyberware-cli-$version-windows-$arch.zip"
$base = "https://github.com/MAGORS-organisation/Kyberware.NET/releases/download/v$version"
$ProgressPreference = 'SilentlyContinue'
Invoke-WebRequest "$base/$archive" -OutFile $archive -UseBasicParsing
Invoke-WebRequest "$base/$archive.sigstore.json" -OutFile "$archive.sigstore.json" -UseBasicParsing
```

Check the archive as [Verify the download](#verify-the-download) shows, then unpack it and add its folder to your
user `Path`:

```powershell
$dir = "$env:LOCALAPPDATA\Programs\Kyberware"
Expand-Archive $archive -DestinationPath $dir -Force
$path = (Get-Item 'HKCU:\Environment').GetValue('Path', '', 'DoNotExpandEnvironmentNames')
$entries = @($path -split ';' | Where-Object { $_ })
if ($entries -notcontains $dir) {
    Set-ItemProperty 'HKCU:\Environment' -Name Path -Value (($entries + $dir) -join ';') -Type ExpandString
    [Environment]::SetEnvironmentVariable('KyberwarePathChanged', '1', 'User')
    [Environment]::SetEnvironmentVariable('KyberwarePathChanged', $null, 'User')
}
```

- `$ProgressPreference = 'SilentlyContinue'` matters in Windows PowerShell 5.1, whose progress bar slows a 45 MB
  download badly. `curl.exe -fLO "$base/$archive"` downloads as well.
- The snippet reads and writes the user `Path` in the registry (`HKCU:\Environment`) as Windows stores it: an
  expandable string whose `%VARIABLE%` entries, such as `%USERPROFILE%`, stay unexpanded. `$env:Path` would copy the
  machine path into the user's, and `[Environment]::GetEnvironmentVariable` with `SetEnvironmentVariable` would
  expand those entries and store them as plain text for good. The folder is added only when it is missing.
- Setting and removing the variable `KyberwarePathChanged` tells Windows that the environment changed, so that a new
  terminal sees the new `Path`.
- Open a new terminal and run `kyberware --version`.

### Upgrade

Download the new release and replace the program; `Expand-Archive -Force` and `install` overwrite it. The
configuration and the stored credentials stay. The CLI does not check for updates.

Install the CLI client that has the same release as the server. If the releases do not match, a command can stop with
one of these messages:

| Message | Exit code | What to do |
|---|---|---|
| `This CLI client is too old for this server.` | 5 | Install the CLI client that the message names. |
| `This server is too old for this CLI client.` | 1 | Update the server first, or install the CLI client of its release. |

The API does not report the release of the server: read it from the image tag (`KYBERWARE_VERSION` in `deploy/.env`
with Compose, the image of the pods with Helm), or ask the operator.

### Uninstall

1. `kyberware logout --all` removes every stored API key and single sign-on session.
2. Delete the program (`/usr/local/bin/kyberware`, `~/.local/bin/kyberware`, or the folder
   `%LOCALAPPDATA%\Programs\Kyberware`).
3. Delete the configuration directory ([Profiles and credentials](#profiles-and-credentials)).
4. On Windows, remove the folder from the user `Path`, again as it is stored in the registry:

   ```powershell
   $dir = "$env:LOCALAPPDATA\Programs\Kyberware"
   $path = (Get-Item 'HKCU:\Environment').GetValue('Path', '', 'DoNotExpandEnvironmentNames')
   $entries = @($path -split ';' | Where-Object { $_ })
   if ($entries -contains $dir) {
       $kept = @($entries | Where-Object { $_ -ne $dir })
       Set-ItemProperty 'HKCU:\Environment' -Name Path -Value ($kept -join ';') -Type ExpandString
       [Environment]::SetEnvironmentVariable('KyberwarePathChanged', '1', 'User')
       [Environment]::SetEnvironmentVariable('KyberwarePathChanged', $null, 'User')
   }
   ```

### From source

With the .NET SDK 11, type `dotnet run --project src/Kyberware.Cli --` wherever these docs say `kyberware`, for
example `dotnet run --project src/Kyberware.Cli -- --help`. For a server built from source this is the matching CLI.

`python .github/scripts/cli-package.py package --rid <rid>` builds the archive the same way as a release, for
example with `--rid linux-x64`, and writes it to `artifacts/cli`. It needs Python 3.12 and the .NET SDK 11, and
downloads about 270 MB of .NET runtime packs on first use. The archive comes out byte for byte identical only with
the same SDK, the same runtime pack and the same `SOURCE_DATE_EPOCH`; [CONTRIBUTING.md](../CONTRIBUTING.md) says
more.

**Licence:** the CLI is part of the Kyberware engine, licensed under the GNU AGPL v3.0 only. The source of each
program is the tagged source of the same release.

## Verify the download

Each archive and the checksum list `kyberware-cli-<version>-sha256sums.txt` come with a Sigstore bundle
(`<file>.sigstore.json`).

- **The checksum** proves that the file matches the list on the release page.
- **The Sigstore signature** proves that `release.yml` of `MAGORS-organisation/Kyberware.NET` built the file for exactly
  this release's tag on GitHub Actions, and that the signature is recorded in Sigstore's public transparency log
  (Rekor).

**Checksum.** Continue in the folder and the shell of the install steps above. On Linux:

```sh
curl -fsSLO "$base/kyberware-cli-$version-sha256sums.txt"
grep "  $archive\$" "kyberware-cli-$version-sha256sums.txt" | sha256sum -c
```

On macOS, which has `shasum` instead of `sha256sum`:

```sh
curl -fsSLO "$base/kyberware-cli-$version-sha256sums.txt"
grep "  $archive\$" "kyberware-cli-$version-sha256sums.txt" | shasum -a 256 -c
```

In PowerShell:

```powershell
Invoke-WebRequest "$base/kyberware-cli-$version-sha256sums.txt" -OutFile "kyberware-cli-$version-sha256sums.txt" -UseBasicParsing
$line = Get-Content "kyberware-cli-$version-sha256sums.txt" | Where-Object { $_.EndsWith("  $archive") }
$hash = (Get-FileHash -Algorithm SHA256 $archive).Hash
if ($line -and $line.Split(' ')[0] -eq $hash) { 'The checksum matches.' } else { 'The checksum does NOT match.' }
```

`Get-FileHash` prints upper-case hex and the list has lower case; `-eq` ignores case, so they compare correctly.

**Signature.** Verifying needs **cosign 3.1.6 or later**
([install](https://docs.sigstore.dev/cosign/system_config/installation/)): the release signs with cosign 3, whose
bundle format older versions do not read by default.

```sh
cosign verify-blob --bundle "$archive.sigstore.json" \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com \
  --certificate-identity "https://github.com/MAGORS-organisation/Kyberware.NET/.github/workflows/release.yml@refs/tags/v$version" \
  "$archive"
```

PowerShell has no `\` continuation, so there it is one line:

```powershell
cosign verify-blob --bundle "$archive.sigstore.json" --certificate-oidc-issuer https://token.actions.githubusercontent.com --certificate-identity "https://github.com/MAGORS-organisation/Kyberware.NET/.github/workflows/release.yml@refs/tags/v$version" $archive
```

The checksum list is verified the same way: download `kyberware-cli-$version-sha256sums.txt.sigstore.json` and run
the command with `--bundle "kyberware-cli-$version-sha256sums.txt.sigstore.json"` and the list as the last argument.
The exact `--certificate-identity` of the tag makes a signature made for another release fail.

**macOS.** The programs carry an ad-hoc signature, which Apple silicon needs to run them, but no Developer ID
signature and no notarization. A file downloaded with a browser is quarantined, and macOS blocks its first start
(macOS 15 says that Apple could not verify that it is free of malware). After verifying the download, remove the
quarantine with `xattr -d com.apple.quarantine ./kyberware`, or allow it once in System Settings › Privacy & Security
› Open Anyway. Files downloaded with `curl` are not quarantined.

**Windows.** The programs have no Authenticode signature. A browser download carries the Mark of the Web, and
Microsoft Defender SmartScreen may show "Windows protected your PC" when the program is started from Explorer (More
info › Run anyway). After verifying the download, `Unblock-File .\kyberware.exe` removes the mark. Where Smart App
Control is on, Windows may block unsigned programs, and it offers no exception for one program.

**Linux** shows no prompt, and `tar` keeps the program's executable mode.

## Sign in

**The server address.** `--server` is the address of the control plane's API:

- with the shipped Compose file (Caddy) and with the chart's default ingress (`exposeControlOnHost: true`), the link
  domain, for example `https://go.example.com`;
- with the chart's `ingress.controlHost` (as `values-production.yaml` sets it), that host;
- in the local quick start, `http://localhost:8081` (the control plane, not the edge on 8080).

The examples here use `https://kyberware.example.com`, a server on its own control host. The CLI never follows
redirects, so give the exact `https://` address.

```sh
kyberware login --server https://kyberware.example.com
```

`kyberware login` asks for what it needs:

- the server address when none is given: `Kyberware server address (for example https://go.example.com):`;
- the API key, without showing what you type: `API key:`;
- when the server offers single sign-on:
  `This server offers single sign-on. Sign in with your browser instead of an API key?`

The key is checked with the server, then stored ([Profiles and credentials](#profiles-and-credentials)).
`kyberware whoami` shows the server, the workspace and the key or account in use. `kyberware logout` signs out of a
profile and `kyberware logout --all` out of every one.

A key is never a command-line argument. `--with-token` reads it from standard input:

```sh
kyberware login --server https://kyberware.example.com --with-token < key.txt
```

```powershell
Get-Content key.txt | kyberware login --server https://kyberware.example.com --with-token
```

PowerShell has no `<` redirection, hence the pipe.

**Scripts and CI** set `KYBERWARE_SERVER` and `KYBERWARE_API_KEY` instead of signing in. The key is used as it is,
never stored, and wins over a stored credential:

```sh
export KYBERWARE_SERVER=https://kyberware.example.com
export KYBERWARE_API_KEY=…
kyberware status --json
```

```powershell
$env:KYBERWARE_SERVER = 'https://kyberware.example.com'
$env:KYBERWARE_API_KEY = '…'
kyberware status --json
```

### Single sign-on

Where the server has an identity provider configured, people sign in with their own account instead of an API key:

```sh
kyberware login --server https://kyberware.example.com --sso
kyberware login --server https://kyberware.example.com --no-browser
kyberware login --server https://kyberware.example.com --device
kyberware login --server https://kyberware.example.com --port 8765
kyberware login --server https://kyberware.example.com --sso --credential-store file
```

- `--sso` opens the browser; the identity provider answers the CLI on `http://127.0.0.1:<port>/callback`.
- `--no-browser` prints the sign-in address to open in a browser on any computer; you then paste the address the
  browser ends on. For SSH sessions and computers without a browser.
- `--device` signs in with a code that you enter on another device, where the identity provider allows it.
- `--port <port>` receives the browser's answer on a fixed port, for identity providers that allow only a fixed
  redirect address.
- `--no-browser`, `--device` and `--port` imply `--sso`. `--credential-store file` keeps the session in the owner-only
  file instead of the keyring.

The tokens are renewed by themselves for as long as the identity provider allows. `kyberware logout` ends the
session at the identity provider where it offers a revocation endpoint.

Every connection of a sign-in, in order:

```
 CLI           browser        identity        Kyberware
                              provider         server
  │               │               │               │
  ├───────────────┼───────────────┼──────────────▶│   1  GET /api/v1/auth/config: provider, client id, audience
  ├───────────────┼──────────────▶│               │   2  GET <authority>/.well-known/openid-configuration
  ├──────────────▶│               │               │   3  opens the sign-in address (--no-browser: you open it)
  │               ├──────────────▶│               │   4  you sign in
  │               │◀──────────────┤               │   5  redirect to http://127.0.0.1:<port>/callback?code=…
  │◀──────────────┤               │               │   6  the code reaches the CLI (--no-browser: you paste it)
  ├───────────────┼──────────────▶│               │   7  token endpoint: the code and the PKCE verifier
  │◀──────────────┼───────────────┤               │      access token and refresh token
  ├───────────────┼───────────────┼──────────────▶│   8  each request: Authorization: Bearer <access token>
  │               │               │◀──────────────┤      the server checks it with the provider's signing keys
  ├───────────────┼──────────────▶│               │   9  token endpoint: the refresh token, for a new access token
  ├───────────────┼──────────────▶│               │  10  --device: device endpoint, then the token endpoint
  ├───────────────┼──────────────▶│               │  11  logout: revocation endpoint, where the provider has one
```

Arrows 2, 7, 9, 10 and 11 start at the CLI on the user's computer: the identity provider must be reachable from
there, not only from the server's network.

### What the identity provider needs

A checklist for the operator of the identity provider:

1. **A public client** for the CLI: no client secret (also called a native or installed application). Its id is the
   server's `ClientId`. The server publishes one client id, which every interactive client shares.
2. **Grants:** the authorization code flow with PKCE (`S256`) and refresh tokens; optionally the device authorization
   grant (RFC 8628) for `kyberware login --device`.
3. **Redirect address** `http://127.0.0.1/callback` with any port (RFC 8252). A provider that cannot ignore the port
   needs `http://127.0.0.1:<port>/callback` registered, and its users sign in with
   `kyberware login --port <port>`. The CLI never uses `localhost` or an `https` redirect.
4. **Scopes:** the server's `Scopes` (default `openid`, `profile`, `email`) allowed for the client, and
   `offline_access` where the provider issues refresh tokens only with it (the CLI asks for it when the provider's
   discovery document lists it).
5. **Access tokens:** signed JWTs (not opaque or reference tokens, not encrypted), `token_type` Bearer (not DPoP),
   with `aud` containing the server's `Audience`. The CLI sends the audience as the `audience` parameter of the
   sign-in; a provider that ignores it needs an audience mapper, or an API scope added to `Scopes`.
6. **Claims in the access token:** `kyberware_tenant` (the workspace slug or id) and `kyberware_role` (`owner`,
   `admin`, `editor` or `viewer`), or the names set in `TenantClaim` and `RoleClaim` (`kyberware whoami` then cannot
   show the role). A GUID `sub` (or `oid`) is recorded as the actor in the audit log.
7. **Discovery** at `<authority>/.well-known/openid-configuration`, reachable from users' computers (no
   container-internal host names), with `issuer` equal to the authority, `authorization_endpoint`, `token_endpoint`,
   and `S256` in `code_challenge_methods_supported` when that member is present; optionally
   `device_authorization_endpoint` and `revocation_endpoint` (RFC 7009, so that `kyberware logout` ends the session).
8. **Lifetimes:** the refresh token's lifetime decides how long users stay signed in; short access tokens are fine.

On the server, the settings are under `Kyberware:Identity:Oidc`:

| Setting | Meaning | Compose | Helm |
|---|---|---|---|
| `Authority` | the identity provider's issuer address; empty turns single sign-on off | `KYBERWARE_OIDC_AUTHORITY` | `control.config.oidc.authority` |
| `ClientId` | the public client of the CLI | `KYBERWARE_OIDC_CLIENT_ID` | `control.config.oidc.clientId` |
| `Audience` | the `aud` every access token must carry | `KYBERWARE_OIDC_AUDIENCE` | `control.config.oidc.audience` |
| `RequireHttpsMetadata` | `true` (the default) outside local tests | — | `control.config.oidc.requireHttpsMetadata` |
| `Scopes` | default `openid`, `profile`, `email`; the CLI adds `offline_access` when the provider lists it | — | — |
| `TenantClaim` | default `kyberware_tenant` | — | — |
| `RoleClaim` | default `kyberware_role` | — | — |
| `DefaultTenant` | the workspace of tokens without a tenant claim | — | — |

The settings without a Compose variable or a Helm key are set as environment variables of the control plane, for
example `Kyberware__Identity__Oidc__TenantClaim=org`, through a Compose override file or Helm `control.extraEnv`.
`Scopes` is a list that already holds the three defaults, and a configured entry is added to them, not put in their
place: `Kyberware__Identity__Oidc__Scopes__0=api://kyberware` gives `openid profile email api://kyberware`. The
defaults cannot be removed.

With Helm `networkPolicy.control.restrictEgress: true`, the control plane needs a `networkPolicy.control.extraEgress`
entry to reach the identity provider.

Single sign-on creates no workspace: the first owner signs in with the bootstrap key ([First steps](#first-steps)).

## First steps

From an empty server to a working link:

1. **Sign in with the bootstrap key**, the owner key the server creates on its first start: with Compose
   `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY` in `deploy/.env`, with Helm `secrets.bootstrapOwnerKey`.

   ```sh
   kyberware login --server https://kyberware.example.com
   ```

2. **Create a named owner key.** Its secret is shown once:

   ```sh
   kyberware keys create --name <name> --role owner
   ```

3. **Sign in again** with the new key: `kyberware login`.
4. **Revoke the bootstrap key**, never before step 3: revoking the key in use locks the profile out.

   ```sh
   kyberware keys revoke root-bootstrap
   ```

5. **See what is left to do:** `kyberware status`.
6. **Set up the workspace.** `kyberware setup` asks for each step. By hand:

   ```sh
   kyberware domains add go.example.com --default
   kyberware domains verify go.example.com --wait
   kyberware apps add ios com.example.shop --team-id ABCDE12345
   kyberware links create https://shop.example.com/autumn --slug autumn
   kyberware links test autumn
   ```

   When the server asks for one, publish the TXT record that `domains add` shows before `domains verify`.
7. **DNS:** the link host must already resolve to the Kyberware server, so that its links answer and the
   association files can be fetched.

## Profiles and credentials

**Configuration directory:**

| System | Directory |
|---|---|
| Windows | `%APPDATA%\Kyberware` |
| macOS | `~/Library/Application Support/Kyberware` |
| Linux | `$XDG_CONFIG_HOME/kyberware`, or `~/.config/kyberware` |

`KYBERWARE_CONFIG_DIR` overrides it. Its `config.json` holds the profiles and no secret.

**Profiles.** A profile is a server with its credential. It is created by signing in:

```sh
kyberware login --profile staging --server https://staging.example.com
kyberware profile list
kyberware profile use staging
kyberware profile remove staging
```

- Only the first profile becomes current by itself; make a later one current with `kyberware profile use <name>`.
  `kyberware profile list` marks the current one with `*`.
- `--profile` or `KYBERWARE_PROFILE` chooses a profile for one command. Options win over environment variables,
  which win over `config.json`.
- A `--server` or `KYBERWARE_SERVER` other than the profile's own server is refused (exit 2): a stored key is never
  sent to another server.

**Credential stores** (`kyberware login --credential-store keyring` or `file`):

| Store | Where |
|---|---|
| `keyring` (the default) on Windows | Windows Credential Manager, target `Kyberware:<profile>` |
| `keyring` on macOS | the login keychain, service `Kyberware`, account `<profile>` |
| `keyring` on Linux | the Secret Service through `secret-tool`, attributes `service=Kyberware` and `profile=<profile>` |
| `file` | `<config dir>/credentials/<profile>`, owner-only (mode 0600 on Unix, an owner-only ACL on Windows) |

A single sign-on session is kept under the entries `<profile>.oidc` and `<profile>.oidc-1` to `<profile>.oidc-8`.

Four cases need attention:

1. With the default `keyring` and no operating system store (Linux without a D-Bus session bus or without
   `secret-tool`; a Windows session without a loaded user profile), `kyberware login` keeps the key or sign-in in the
   owner-only file and prints a warning.
2. A keyring that exists but is locked, typically over SSH into a macOS or Linux desktop, must be unlocked first, or
   sign in with `--credential-store file`.
3. Single sign-on tokens never fall back to the file: a session stored in a keyring is renewed in that keyring only.
4. A profile stored in a keyring that this session cannot reach fails with exit 4: run the command where the keyring
   is available, for example in a desktop session, or set `KYBERWARE_API_KEY`.

**Environment variables:**

| Variable | Effect |
|---|---|
| `KYBERWARE_SERVER` | the server, when `--server` is not given |
| `KYBERWARE_PROFILE` | the profile, when `--profile` is not given |
| `KYBERWARE_API_KEY` | an API key used as it is, never stored; wins over a stored credential |
| `KYBERWARE_CONFIG_DIR` | the configuration directory |
| `KYBERWARE_EDITOR` | the editor of `links rules edit`, then `VISUAL`, then `EDITOR`; default `notepad.exe` on Windows, `vi` elsewhere |
| `NO_COLOR` | any value turns colors off |
| `TERM=dumb` | no colors and no cursor movement |
| `HTTPS_PROXY`, `NO_PROXY` | the proxy for the server and the identity provider, and the hosts that bypass it |

## Commands

```
Usage: kyberware <group> <action> [arguments] [options]
```

`--help` works on every level: `kyberware --help`, `kyberware links --help`, `kyberware links create --help`. Global
options, accepted by every command:

| Option | Effect |
|---|---|
| `--profile <name>` | the profile to use |
| `--server <url>` | the server address; with a stored profile it must be that profile's server |
| `--output table\|json\|yaml\|csv` | the output format, default `table` |
| `--json` | the same as `--output json`; wins over `--output` |
| `--no-color` | no colors |
| `--verbose` | every request and its status on standard error; credentials are never shown |
| `--yes` | answer yes to every confirmation question |

### Addressing objects

| Object | Named by |
|---|---|
| link | slug (`autumn`), short URL (`go.example.com/autumn`) or id; `--domain <host>` when the slug exists on several domains |
| app | bundle id or package name (`com.example.shop`), `ios:<bundle-id>`, `android:<package-name>` or id; a bundle id registered on both platforms needs the prefix, except with `--app` of the link commands, which takes the app of each platform |
| domain | host (`go.example.com`) or id |
| API key | name, prefix or id |
| SDK key | prefix or id |
| link template | name or id |
| webhook | id, short id, URL, or host (`hooks.example.com`) |
| webhook delivery, abuse report | id, or the last 8 characters of its id |
| workspace | slug, id or short id |
| quarantined link (`abuse quarantine`, `abuse release`) | the numeric link id, as `kyberware abuse queue` shows it |

A short id is the last 8 hexadecimal digits of an id.

### Instance operator

Some commands act on the whole server, not on one workspace: `abuse queue`, `abuse decide`, `abuse quarantine`,
`abuse release`, and every `workspaces` command. Only the instance operator may run them. The server decides who that
is in this order:

1. the owners of the workspace that `KYBERWARE_INSTANCE_TENANT_ID` names (Helm `control.config.instanceTenantId`);
2. otherwise the owners of the bootstrap workspace `default`, the one the bootstrap key belongs to, while
   `KYBERWARE_BOOTSTRAP_ENABLED` is on (the default);
3. otherwise, with `KYBERWARE_SINGLE_TENANT=true` (Helm `control.config.singleTenant`), the owners of the server's only
   workspace;
4. else nobody.

The key must be an owner key with the scope `tenants:write` or with no scopes; with single sign-on, the owner role.

`KYBERWARE_SINGLE_TENANT=true` is meant for a server with one workspace and makes no owner of another workspace an
operator. While it is on and `KYBERWARE_INSTANCE_TENANT_ID` is not set, the server keeps to one workspace: once one
exists, the bootstrap workspace included, `workspaces create` fails with exit 5 and "This server runs in
single-workspace mode, which allows only one workspace (deleted ones aside)." A server with several workspaces names its
operator with `KYBERWARE_INSTANCE_TENANT_ID`.

### `status` and `setup`

`status` checks the server and the workspace you are signed in to: what is left to set up and what needs attention.
`setup` sets up your workspace step by step: domain, DNS check, app, first link and SDK key.

```sh
kyberware status
kyberware status --json
kyberware setup
```

- `status` only reads, and exits 0 whenever it can report, also when something needs attention; scripts read
  `needs_attention` from `kyberware status --json`.
- `setup` asks questions, so it needs a terminal and the table format (otherwise exit 2, with the commands that do
  the same steps). Its SDK key step shows the key's secret once. After Ctrl+C what is done stays done; run it again
  to continue.

### `links`

Create, change and test short links and their routing rules.

```sh
kyberware links list --tag q4 --status active --limit 20
kyberware links create https://shop.example.com/autumn --slug autumn --title "Autumn campaign" --app com.example.shop --tag q4
kyberware links edit autumn --expires-at 2026-12-31T23:59 --note "Ends with the season"
kyberware links versions autumn
kyberware links delete autumn
```

- `--app` turns the store addresses of a registered app into app-or-store routing rules.
- `links list` shows the newest 50 links. `--limit` shows up to 100,000, and `--all` shows every link. When a command
  that reads a long list comes to the rate limit of the server, it waits for up to one minute and then continues. If it
  must wait for more than 30 seconds before the first page, it ends with exit code 1.
- `links versions` shows the newest 50 versions of a link. `--limit` shows up to 500, and `--version <n>` shows one
  version in full, however old it is. When the server cannot read one of the values of a stored version, the command warns
  you and shows only who changed it and when.
- `links edit` with an empty value removes it, for example `--expires-at ""`, `--starts-at ""`, or `--template ""`.
- Times without an offset, such as `2026-12-31T23:59`, are local time.
- `links archive <link>` switches a link off; its slug stays reserved and its history readable.
  `links delete <link>` deletes the link with its history and asks you to type its slug.

### `links rules`

Show and change the routing rules of a link.

```sh
kyberware links rules show autumn --output yaml
kyberware links rules edit autumn
kyberware links rules edit autumn --file rules.yaml
kyberware links rules add autumn --platform android --country SK,CZ --then app-or-store --app com.example.shop
kyberware links rules move autumn android-sk-cz --position 1
```

- `links rules edit <link>` opens the rules as YAML in `KYBERWARE_EDITOR`, `VISUAL` or `EDITOR` (default
  `notepad.exe` on Windows, `vi` elsewhere). When the rules are not valid, the CLI lists the problems and asks
  `Open the editor again to fix them?`; closing the editor without a change gives up. Windows 11 Notepad returns at
  once when a Notepad window is already open ([Troubleshooting](#troubleshooting)).
- `--file` applies a YAML or JSON file without an editor, for example one that
  `kyberware links rules show <link> --output yaml` wrote; `-` reads standard input.
- `links rules remove <link> <rule-id>` asks first.
- `unknown condition` in the table names a condition that this CLI client does not know. The rule does not match on a
  server that does not know it either, except when it blocks. `links test` shows this.

### `links templates`

Manage the templates that prefill new links. The API calls them campaigns.

```sh
kyberware links templates create --name "Winter sale" --target-url https://shop.example.com/winter --tag winter
kyberware links templates list
kyberware links create --template "Winter sale" --slug winter
```

- A link created with `--template` takes the template's values for everything it does not set itself. If the default rule
  of the template goes to the target URL of the template, it goes to the target URL of the link.
- `links templates edit` changes only the values that you name. A new target URL also changes a default rule that goes to
  the old one.
- `links templates delete <template>` asks you to type the template's name; links created from it keep their values.

### `links test`, `qr`, `import`

`links test` shows where a link sends a given client, rule by rule, without counting a click. `links qr` saves the
QR code of a link as an SVG or PNG file. `links import` creates many links from an NDJSON or CSV file.

```sh
kyberware links test autumn --preset iphone-instagram
kyberware links test autumn --platform android --country SK --channel in_app_ig
kyberware links test --list-presets
kyberware links qr autumn -o autumn.png --size 512
kyberware links import links.csv --dry-run --report import.ndjson
```

- `links test --output csv` writes one row for each rule, with the values of the API: `rule_number`, `rule_id`,
  `result`, `reason` and `detail`. In a script, use `reason`: the text in `detail` can change.
- `links import`: `--dry-run` checks every row and creates nothing; `--report <path>` writes the result of every row;
  `--resume <report>` skips the rows an earlier run created, for example
  `kyberware links import links.csv --resume import.ndjson --report import2.ndjson`.
- In an NDJSON file, write each time with `Z` or an offset, for example `2026-12-31T23:59:00Z` or
  `2027-01-01T00:59:00+01:00`. The server reads a time without them as UTC. In a CSV file, such a time is local time.
- In an NDJSON file, the server refuses a row with an unknown field, and with a value in a routing rule that is not exactly
  one of its names, for example `Web` in place of `web`.
- A file written by `kyberware links list --output csv` imports unchanged: the import removes the `'` that CSV output
  puts before formula characters ([Output formats](#output-formats-and-scripting)). A cell, or a part after a `;` or
  a line break, that really begins with `'` followed by `=`, `+`, `-`, `@`, a tab or a carriage return (also after
  one `"`) loses that `'`.
- `links import --from firebase` reads an export of Firebase Dynamic Links, and `--activate-archived` switches its
  archived links on: [Move from Firebase Dynamic Links](#move-from-firebase-dynamic-links).
- `links qr` never writes the image to a terminal; `--force` replaces an existing file.

### Move from Firebase Dynamic Links

Google ends Firebase Dynamic Links on January 11, 2027. After this date, each Dynamic Link answers 404, also on a custom
domain. `kyberware links import <file> --from firebase` makes your links again from the export of Google Takeout.

- **A custom domain** keeps its addresses. You point its DNS record to Kyberware after the import.
- **A `page.link` domain** belongs to Google, and you cannot keep it. Its links get new addresses on a domain of your
  own.

You need:

- a Google Account that owns the Firebase project;
- the control plane and the CLI client of the same release, `1.0.0-a3` or later. An older control plane refuses a slug
  of exactly 8 letters or digits. For a link with a forced redirect, it gives an installed app no deep link;
- an API key with the role `admin` or `owner`. If the key has scopes, it needs `links:read`, `links:write`,
  `domains:read`, `domains:write`, `apps:read` and `apps:write`.

For steps 4 and 5 alone, an API key with the role `editor` and the scopes `links:write` and `domains:read` is enough.
Without `apps:read`, the command cannot check your apps. Without `links:read`, it cannot find the links of an
interrupted import.

**Limits.** Read them before you start:

- **Path before the slug:** `https://links.example.com/share/abcd` becomes `https://links.example.com/abcd`. Redirect
  the old address in your reverse proxy. An installed app that opens the old address gets no deep link.
- **Upper and lower case:** Kyberware ignores the case of a slug. When two links differ only in case, the command
  refuses both rows. Keep one of them in the file.
- **Deferred deep links** need the consent mode `full` ([workspace](#workspace-and-workspaces)) and the consent of the
  visitor. The default consent mode is `aggregate_only`, and no link then has a deferred deep link. An installed app
  gets its deep link in each consent mode.
- **Fallback links:** on a platform with a fallback link (`ifl` or `afl`), a phone without the app opens the fallback
  page and not the store. Thus there is no deferred deep link on this platform. The same is true for an iOS app whose
  address in the App Store Kyberware does not know. A desktop fallback link (`ofl`) has no effect on phones.
- **Forced redirects:** when a link with a forced redirect goes to the App Store, an iPhone opens the App Store directly.
  The visitor sees no claim code, except in an in-app browser.
- **Android:** a visitor without the app sees the interstitial before Google Play.
- **Dry run:** it cannot see that a slug is in use, that a host has no DNS record, or that the data of a link is too
  large (about 2.7 kB). The import then reports the row as `failed`, creates the other links and exits with 5.

**Fields.** The import puts the fields of the export into these places:

| Field of the export | In Kyberware |
|---|---|
| Short link | The slug: the last part of the path, in lower case. |
| Deep link (`link`) | The target URL. For a link with an app, also the deep link path. |
| Desktop fallback link (`ofl`) | The target URL, in place of the deep link. |
| iOS bundle ID (`ibi`), Android package name (`apn`) | The routing rules `app-ios` and `app-android`. |
| iOS app store ID (`isi`), iTunes connect `at`, `ct`, `mt`, `pt` | The App Store address in `app-ios`. A link with an iOS fallback link does not use it. |
| iOS fallback link (`ifl`), Android fallback link (`afl`) | The web page for a phone without the app, in place of the store. |
| Enable forced redirect? (`efr`) | `interstitial: never` in `app-ios`, when this rule goes to the App Store. |
| iOS custom scheme (`ius`) | Not in the link. The command compares it with the custom scheme of the registered app. Without a registered app, the report names it as not imported. |
| Social title, description, image link (`st`, `sd`, `si`) | The Open Graph metadata. |
| UTM source, medium, campaign, term, content | The UTM parameters. |
| Link name, Creation timestamp | The title, and a part of the description. |
| Archived? | An archived link is switched off. `--activate-archived` switches it on. |
| iOS iPad fallback link (`ipfl`), iOS iPad bundle ID (`ipbi`) | Not imported, unless the value for the iPhone is the same. |
| iOS and Android minimum version (`imv`, `amv`) | Not imported, unless the value is `0`. |

**Procedure:**

> **WARNING — Data Loss:** On January 11, 2027, Google marks the data of your links for deletion. Export all links
> before this date.

1. **Export the links** as [Google's guide](https://firebase.google.com/support/guides/export-dynamic-links) describes.
   In Google Takeout, select the links of your apps and of the REST API under "Advanced". Without this selection, the
   export has only the links from the Firebase console. The export can take a day. Unpack the archive that you get from
   Google. It has one CSV file for each domain.
2. **Add the domain** that will serve the links:

   > **WARNING — Links Offline:** `domains add` tells you to point the domain to Kyberware. If the domain serves your
   > Dynamic Links now, do not change this DNS record before step 8. Until the import, Kyberware answers 404 for each
   > link.

   ```sh
   kyberware domains add go.example.com
   ```

   If the command shows a DNS TXT record, publish this record now. It does not change where the domain points. Then run
   `kyberware domains verify go.example.com`. The ownership check must pass. The other checks can fail until the domain
   points to Kyberware.
3. **Register your apps** and pair them with the domain:

   ```sh
   kyberware apps add ios com.example.shop --team-id ABCDE12345 --store-id 123456789 --custom-scheme shop --domain go.example.com
   kyberware apps add android com.example.shop --fingerprint <sha256> --domain go.example.com
   ```

   If you need deferred deep links, set the consent mode too: `kyberware workspace edit --consent-mode full`. This
   command needs the role `owner` ([workspace](#workspace-and-workspaces)).
4. **Check each file.** This command creates no link:

   ```sh
   kyberware links import links.csv --from firebase --domain go.example.com --dry-run --report check.ndjson
   ```

   `--domain` names the domain that serves the links in Kyberware. You can omit it when your workspace has the domain of
   the file. Read the warnings. They name the values that Kyberware does not import, unknown columns, and apps that are
   not registered. If rows are `invalid`, the command lists them and exits with 5. Correct them before step 5.
5. **Import each file** and keep its report:

   ```sh
   kyberware links import links.csv --from firebase --domain go.example.com --tag firebase --report import.ndjson
   ```

   Use a different report name for each file, for example `import-<domain>.ndjson`. For each link, the report has the
   old address in `ref` and the new one in `short_url`. `detail` names the values that Kyberware did not import. The
   report is your list of the old and the new addresses, so do not replace it with `--force`.
6. **Test some links** for each platform:

   ```sh
   kyberware links test <slug> --preset iphone-safari
   kyberware links test <slug> --preset android-chrome
   kyberware links test <slug> --preset desktop
   ```

7. **Release your app** with a Kyberware SDK. An app version with only the Firebase SDK cannot read the new links.
   Create an SDK key for each app:

   ```sh
   kyberware apps sdk-keys create ios:com.example.shop
   kyberware apps sdk-keys create android:com.example.shop
   ```

   Add the SDK, the SDK key and the domain of the new links to the app. The documents of the
   [iOS SDK](../sdk/ios/README.md) and the [Android SDK](../sdk/android/README.md) describe each step.
8. **Change the addresses** when your users have the new app version.
   - For a custom domain, make sure that your reverse proxy serves this domain too
     ([README](../README.md#known-limitations), "Single-Domain TLS/Ingress"). Then point the DNS record to Kyberware,
     and run `kyberware domains verify <domain>`. Each check must pass.
   - For a `page.link` domain, replace each old address with the new address from the report.
9. **Open some links** on a phone with the app and on a phone without the app. Each link must open the correct content.

**After an interrupted import:** run the command that the error message names, and add `--report` with a new name. With
`--resume`, the command looks for the links whose earlier result is `unknown`. It sends only the links that do not
exist.

**A deep link whose host has no DNS record:** Kyberware refuses the link. Write a web page into `Desktop fallback link
(ofl)`. If the link has no app for a platform, or no store page for its app, write one into the fallback link of this
platform too. Then run the import again with `--resume`, as for new links.

**A file from a spreadsheet program:** the command needs commas between the values. In a region with a decimal comma,
Excel writes semicolons. Save the file with a different program, for example Google Sheets or LibreOffice.

**New links after the export:** your app can make Dynamic Links until January 11, 2027. Export again, and give the
newest report to `--resume`. The command then imports only the links that this report does not have. The new report has
the links of the earlier runs too:

```sh
kyberware links import links.csv --from firebase --domain go.example.com --tag firebase --resume import.ndjson --report import2.ndjson
```

### `domains`

Manage the domains of your short links, their DNS check and app association files.

```sh
kyberware domains add go.example.com --default
kyberware domains verify go.example.com --wait --timeout 30m
kyberware domains edit go.example.com --consent-mode aggregate_only
kyberware domains history go.example.com
```

- `domains add` shows the DNS TXT record to publish when the server asks for one.
- `domains verify <domain>` checks the ownership record, HTTPS and the association files
  (`/.well-known/apple-app-site-association`, `/.well-known/assetlinks.json`); a failed check exits with 5. `--wait`
  checks the record every 30 seconds until it is found, for at most `--timeout` (default 10 minutes).
- `domains history <domain>` reads the newest 200 results, which are about 50 checks. `--limit` reads up to 5,000.
- A domain's `--consent-mode` can only tighten the workspace's.
- `domains remove <domain>` removes a domain that has no links and asks you to type its host.
- When another workspace has the host, `domains add` fails with exit 5. If the server asks for the DNS TXT record and
  does not find it, the command also shows the record that proves your ownership; with `--json`, the hint on standard
  error names it. Publish the record, run `domains add` again, and then run `domains verify`. The record belongs to your
  workspace: a key of another workspace, for example the key of the instance operator, gives a different one. `setup` also
  shows the record, and asks for the host again.
- On a server that asks for the DNS TXT record, a domain can lose its host while it is switched off and its ownership
  was never verified. A workspace that published its own record for the host can take it at any time, but not while a
  link of the domain is in quarantine and visitors used the domain. When the domain has no links, no apps and no counted
  click, any workspace can take the host from 24 hours after the registration of the domain (the default of the server).
  The server counts a click up to about 75 minutes later, and only if its link still exists. With the experimental
  ClickHouse provider, it counts no clicks for this rule. To keep the host, run `domains verify`.
- A domain that lost its host has a host that ends with `.invalid`, and it can never be verified. Its links stay, but
  they do not open. Create them again on another domain, then delete them here and remove the domain.

### `apps` and `apps sdk-keys`

Register the mobile apps your links open, and their SDK keys.

```sh
kyberware apps add ios com.example.shop --team-id ABCDE12345 --store-id 123456789
kyberware apps sdk-keys create ios:com.example.shop
kyberware apps list
```

- An Android app: `kyberware apps add android com.example.shop --fingerprint <sha256>`, where `<sha256>` is the
  SHA-256 fingerprint of the app signing key's certificate (Play Console › Test and release › App integrity), not
  the upload key's.
- `apps sdk-keys create <app>` shows the key's secret once. When the bundle id is registered on both platforms, name
  the app with `ios:` or `android:`.
- `apps remove <app>` removes the app with its SDK keys and recorded installs, and asks you to type its bundle id;
  `apps sdk-keys revoke <app> <key>` asks you to type the key's prefix.

### `webhooks` and `webhooks deliveries`

Send the events of your workspace to your own HTTPS endpoints, and check their deliveries.

```sh
kyberware webhooks add https://hooks.example.com/kyberware --event attribution.created
kyberware webhooks test hooks.example.com
kyberware webhooks deliveries list --status failed
kyberware webhooks deliveries replay-dead --limit 100
```

- `webhooks add` shows the signing secret once. It also names the key that signs `v2` now. The server replaces this key
  regularly, so your endpoint must select the key by the `kid` of each delivery
  ([Webhook Signing Keys](../README.md#webhook-signing-keys)).
- `link.created` and `link.updated` carry `link_id`, `domain_id`, `slug` and `version`, and are sent for single
  creates, bulk imports, edits and archiving.
- `webhooks remove <webhook>` switches a webhook off for good and asks you to type its host.
- `webhooks deliveries list` reads the newest 100 deliveries. `--limit` reads up to 10,000.
- `webhooks deliveries replay <delivery>` sends one failed delivery again. A short id finds only the newest 1,000
  deliveries: name an older delivery by its whole id.

### `stats`

Show the clicks, installs and conversions of the workspace.

```sh
kyberware stats summary --last 7d
kyberware stats summary --from 2026-11-01 --to 2026-11-30 --platform ios
kyberware stats breakdown country --last 30d --limit 20
kyberware stats funnel --link autumn
kyberware stats quality --last 90d
```

- The period: `--from` and `--to` (a date includes the whole day) or `--last`; the default is the last 30 days, the
  longest 731 days.
- `--country` narrows the clicks; what else it narrows depends on the report. `--platform` narrows all numbers. In a
  breakdown (`stats breakdown`, its export, and the channels of `stats summary`), the browser of the click decides for
  all of them. In the other numbers, the browser decides for the clicks, and the app for the installs and conversions.
- `--link` and `--template` narrow all numbers too. Only the installs that are attributed to these links count, and only
  the conversions that these installs sent after the click.
- `stats breakdown <dimension>` ranks by `country`, `region`, `platform`, `os-family`, `device-class`, `channel`,
  `language`, `referrer-host`, `decision`, `link`, `template` or `ab-bucket`, for example
  `kyberware stats breakdown link --template "Winter sale"`.
- `stats breakdown` also shows the conversion values, with one amount for each currency. They belong to the click of an
  attributed installation, so they need the consent mode `full`.
- `stats export` saves a report as CSV or Parquet:
  `kyberware stats export --report breakdown --dimension channel -o channels.csv`,
  `kyberware stats export --format parquet -o clicks.parquet`.

### `watch`

Follow clicks, installs, webhook deliveries and abuse reports live until you press q.

```sh
kyberware watch
kyberware watch --last 1h --interval 10s
kyberware watch --json --stop-after 5m
```

- In the panel, q or Esc quits, p pauses and resumes; Ctrl+C exits with 130.
- The panel needs a terminal. Without one, use a machine format: `--json` (NDJSON, one JSON object per line),
  `--output yaml` or `--output csv`.

### `abuse`

Read the abuse reports against your links. The instance operator also decides them and quarantines links.

```sh
kyberware abuse reports --all
kyberware abuse queue
kyberware abuse decide 9c41d7e2 --decision rejected --note "The target is the company's own shop."
kyberware abuse quarantine 7319422148110589953 --reason "Phishing page reported by the bank."
```

- Every workspace reads the reports against its own links with `abuse reports`. `abuse queue`, `abuse decide`,
  `abuse quarantine` and `abuse release` are for the [instance operator](#instance-operator) only.
- `abuse reports` and `abuse queue` read the oldest 200 reports of each status. `--limit` reads up to 10,000 of each.
- `abuse quarantine <link-id>` and `abuse release <link-id>` ask first. When Valkey does not answer, they succeed, but
  the short link can keep its old state for up to 10 minutes. The log of the control plane then has a warning that names
  the short link (event 5902). When Valkey works again, run the same command again.

### `keys`

Manage the API keys of the workspace.

```sh
kyberware keys list --all
kyberware keys create --name laptop --role admin --expires-in 90d
kyberware keys revoke root-bootstrap
```

- `keys create` shows the secret once. A key's role cannot be stronger than the role of the key in use.
- `keys revoke <key>` asks you to type the key's name.
- The last owner key that can manage API keys cannot be revoked with an API key (exit 5); with single sign-on only
  with a typed confirmation in a terminal ([Output formats](#output-formats-and-scripting)).
- Keep two owner keys without scopes, and store one of them away from daily use. Without single sign-on, the server has
  no command that restores access after you lose the last owner key.

### `workspace` and `workspaces`

`workspace` shows and changes the workspace you are signed in to. `workspaces` manages every workspace on the
server.

```sh
kyberware workspace show
kyberware workspace edit --name "Acme Group"
kyberware workspace edit --consent-mode full
kyberware workspaces create acme --name "Acme Inc." --consent-mode aggregate_only
kyberware workspaces edit acme --suspend
```

- `workspace edit` changes the name and the consent mode of your own workspace. It needs the owner role, and an API key
  with scopes needs `tenants:read` and `tenants:write`.
- Every `workspaces` command is for the [instance operator](#instance-operator) only. Only the operator can suspend a
  workspace, make it active again, or delete it.
- Each owner of a workspace can also make its consent mode wider, and no setting of the server prevents this. If you
  operate a server for other organisations and this decision must stay with you, first create two owner keys of each
  workspace with each scope except `tenants:write` (`--role owner --scope links:read,links:write,domains:read,domains:write,apps:read,apps:write,tenants:read,keys:read,keys:write,analytics:read`).
  They are for the work that needs an owner, for example API keys, webhooks, and the export. A key can issue only keys
  with its own scopes. Thus these keys cannot issue a key with `tenants:write`. With fewer scopes, nobody could issue a
  key for short links later. Then revoke the other owner keys, and give the people of the workspace the role `admin` at
  the identity provider.
- Deferred deep linking needs the consent mode `full`.
- In the consent mode `off`, the server stores no installs and no events of your apps, so `stats` counts none. A change
  to `off` does not delete the data from before.
- A workspace slug cannot be changed and is never used again. `workspaces delete <workspace>` asks you to type the
  slug; `workspaces edit <workspace> --suspend` asks first.

### `privacy`

Handle data protection requests about the people who installed your apps.

```sh
kyberware privacy erase 3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13
```

- `privacy erase` erases the installs, attributions and SDK events of one install id, and asks you to type the id.
- The command refuses an id with white space, a control character or `/`, and the ids `.` and `..`. A server before
  `1.0.0-b1` can have stored such an id. Then the operator of the server erases it (see
  [README.md](../README.md#erase-an-old-installation-id)).
- **Data subject requests:** `kyberware privacy erase <install-id>` and the API erase the installs, the attributions
  and the SDK events stored in PostgreSQL for one `install_id`, and replace `payload->'data'->>'install_id'` with
  `"[erased]"` in stored `webhook_deliveries` payloads (`kyberware webhooks deliveries list --all --payload`). The
  `click_id` field, copies already delivered to external webhook endpoints, and (with the ClickHouse analytics provider)
  SDK events mirrored to ClickHouse remain outside PostgreSQL erasure. Claim codes, login hints and click events have no
  `install_id`, so the erasure leaves them too. By default, the server deletes a claim code and a login hint within
  three days, and a click event after 30 days.
  `kyberware export` (the API's `GET /api/v1/exports/tenant`) downloads a ZIP of the workspace's records: the
  workspace, domains, apps, campaigns, links, webhooks, API keys, installs, attributions, abuse reports and the audit
  log. It leaves out click events, SDK events, webhook deliveries and the domain check history;
  `kyberware stats export` exports the analytics.

### `export`

Download the workspace's settings, links, installs, attributions, abuse reports and audit log as one ZIP file.

```sh
kyberware export -o kyberware-export.zip
```

- What the ZIP holds and leaves out: [`privacy`](#privacy).
- `-o` names a file, or a directory to save it in under the server's file name; the ZIP is never written to a
  terminal.

### `completion`

Print the script that completes `kyberware` commands in your shell: [Shell completion](#shell-completion).

## Output formats and scripting

`--output table|json|yaml|csv` chooses the format; `--json` is short for `--output json` and wins over `--output`.

- **Streams:** data goes to standard output. Success and information lines go to standard output in tables and to
  standard error in json, yaml and csv, so that standard output holds only the data. Warnings and errors always go
  to standard error.
- **Colors** are off with `--no-color`, `NO_COLOR`, `TERM=dumb`, or when the output is not a terminal. Nothing is
  wrapped when the output is not a terminal.
- **Times:** tables in the local time zone, CSV in ISO 8601 UTC, JSON and YAML as the API sends them.
- **Numbers** in tables are formatted for reading, for example `1,204`, `12.4%` and `12.4 MB`.
- **CSV** follows RFC 4180: a header row, CRLF line ends, no byte order mark. A text cell, and every part of it after
  a `;` or a line break, that starts with `=`, `+`, `-` or `@` (also after spaces), a tab or a carriage return, or
  with one `"` followed by one of these, gets a leading `'`, so that a spreadsheet does not run it as a formula.
  Numbers and one-time secrets stay as they are. On a terminal, control characters are shown as U+FFFD. Open CSV in
  Excel with Data › From Text/CSV, not with a double-click: a double-click in a locale whose list separator is `;`
  (such as Slovak, Czech or German) splits the file at every `;`. `links import` reads such a file back without the
  added `'`. Use `--json` for exact values.
- **Confirmations:** an action that cannot be undone asks you to type the object's slug, host, bundle id, prefix,
  name or install id; other changes ask y/N. `--yes` answers both. The exception is the last owner key that can
  manage API keys: in an API key session it cannot be revoked at all (exit 5), and in a single sign-on session only
  with a typed confirmation in a terminal, which `--yes` does not answer. Without a terminal and without `--yes`, a
  question ends the command with exit 2. A declined question prints a `·` line, changes nothing and exits 0.
- **Secrets shown once:** `keys create`, `apps sdk-keys create`, `webhooks add` and the SDK key step of `setup`
  show a new secret once, and no command shows it again: save it right away.
- **Downloads** (`links qr`, `stats export`, `export`): `-o, --file <path|->` names the file, and `-` writes to
  standard output; `--force` replaces an existing file. Files are owner-only on Unix. Binary output is never written
  to a terminal. In PowerShell, pipes and > can change non-ASCII and binary data; pass a file name instead.
- **`watch --json`** writes NDJSON, one JSON object per line.
- **`--verbose`** writes every request and its status to standard error; credentials are never shown.

Examples in bash:

```sh
kyberware links list --tag q4 --json | jq -r '.[].short_url'
kyberware privacy erase "$install_id" --yes --json > erase.json || echo "erase failed: exit $?" >&2
```

And in PowerShell, where the parentheses make Windows PowerShell 5.1 enumerate the JSON array (without them it
prints one empty row):

```powershell
(kyberware links list --tag q4 --json | ConvertFrom-Json) | Select-Object slug, short_url
kyberware privacy erase $installId --yes --json
if (!$?) { throw "kyberware failed with exit code $LASTEXITCODE" }
```

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success. Also a declined confirmation, and `status` whenever it prints its report (scripts read `needs_attention`). |
| 1 | The server or the network failed. Also a server that is too old for this CLI client or that does not have the operation, an answer this CLI cannot read, a broken download, or a closed standard output. |
| 2 | Usage: the command line is not valid. Also a question without a terminal and without `--yes`, an existing file without `--force`, binary output to a terminal, and a server other than the profile's. |
| 3 | Not found. |
| 4 | Not signed in, or the credential may not do this. |
| 5 | Invalid data, a conflict or a failed check (`domains verify`, the last owner key). Also a CLI client that is too old for the server. |
| 130 | Cancelled with Ctrl+C. |

## Shell completion

`kyberware completion <shell>` prints a script that completes commands, options and values when you press Tab:

| Shell | Where | Load in this shell | Load in every new shell |
|---|---|---|---|
| PowerShell 7 | Windows, macOS, Linux | `kyberware completion powershell \| Out-String \| Invoke-Expression` | Add that line to the file `$PROFILE` names. Create it first if it is missing: `if (-not (Test-Path $PROFILE)) { New-Item -ItemType File -Path $PROFILE -Force }`. Faster start: save the script once (`kyberware completion powershell > "$HOME/.kyberware-completion.ps1"`) and put `. "$HOME/.kyberware-completion.ps1"` in `$PROFILE`. |
| Windows PowerShell 5.1 | Windows | the same | The same; its `$PROFILE` is a different file from PowerShell 7's. A profile runs only when the execution policy allows local scripts (`Get-ExecutionPolicy`; see `Get-Help about_Execution_Policies`). |
| bash 3.2 or later | Linux, macOS, Windows (Git Bash) | `eval "$(kyberware completion bash)"` | Add that line to `~/.bashrc` (macOS Terminal starts login shells: `~/.bash_profile`). With bash-completion 2 installed, save it once instead: `mkdir -p ~/.local/share/bash-completion/completions` and `kyberware completion bash > ~/.local/share/bash-completion/completions/kyberware`. `source <(…)` is not offered: bash 3.2 (macOS) silently ignores it. |
| zsh 5.0 or later | macOS (default shell), Linux | `source <(kyberware completion zsh)`; needs `compinit` (Oh My Zsh and Prezto run it; otherwise `autoload -Uz compinit && compinit`) | Add that line to `~/.zshrc` after `compinit`. Or save it once on `$fpath`: `mkdir -p ~/.zfunc`, `kyberware completion zsh > ~/.zfunc/_kyberware`, and `fpath=(~/.zfunc $fpath)` in `~/.zshrc` before `compinit` (run `rm -f ~/.zcompdump; compinit` once if it does not appear). |
| fish 3.0 or later | Linux, macOS | `kyberware completion fish \| source` | `kyberware completion fish > ~/.config/fish/completions/kyberware.fish` (fish loads it the first time you complete `kyberware`). |
| cmd.exe | Windows | not supported: cmd has no programmable completion | Use PowerShell. |

- Generate each script from its own shell: in Windows PowerShell 5.1 `>` writes UTF-16, which bash, zsh and fish
  cannot read (PowerShell itself reads it). WSL is Linux: install the Linux program there.
- The scripts run the program you typed when it resolves to an executable (`./kyberware`, `.\kyberware.exe`, a full
  path), else the first `kyberware` on `PATH`; with neither, Tab completes nothing. Leading `NAME=value` words and
  `env` are skipped first; when the word after them is not the program word of `kyberware` (bash: the command bash
  names in `$1`; zsh and fish: a word whose file name is `kyberware` or `kyberware.exe`), Tab runs nothing and
  completes nothing.
- Candidates appear in the CLI's order (the help order for commands) in PowerShell, bash 4.4 or later, zsh and fish;
  bash 3.2 to 4.3 sort them alphabetically (no `nosort` there).
- **What Tab completes:** commands, options, the values of options with a fixed set (formats, roles, platforms,
  statuses, events, dimensions, consent modes and more), profile names and server addresses from `config.json`.
  Completion works offline: it never asks the server and never opens a credential store, so link slugs, hosts and
  ids are not completed.
- Each Tab starts the program once; the release programs start in about 50 ms.

## Troubleshooting

1. **Boxes or question marks instead of `✓ ✗` or the panel corners, or coarse charts,** in the classic Windows
   console (conhost): its default font, Consolas, lacks `✓ ✗` and most block characters, and conhost takes a missing
   character from another font on some lines only. There the CLI draws its charts with characters Consolas has:
   sparklines of three heights (`_▄█`) and bars in halves of a cell (`█▌`). Windows Terminal, the default terminal on
   Windows 11, shows every character and gets sparklines of eight heights and bars in eighths of a cell. Every symbol
   comes with text, so nothing is lost. In conhost a font such as Cascadia Mono shows ✓ and the panel corners, but not
   ✗; Lucida Console lacks the panel corners too.
2. **The credential store does not work:** see the four cases in
   [Profiles and credentials](#profiles-and-credentials).
3. **`Cannot reach …`:** check `--server` and run the command again with `--verbose`.
   - The CLI never follows redirects. When the message says that the server redirected the request, give the address
     it redirects to (`https://…`, not a redirecting `http://` address).
   - A proxy is taken from `HTTPS_PROXY` and `NO_PROXY`.
   - A server whose certificate comes from an internal authority (for example Caddy with `KYBERWARE_TLS=internal`)
     fails until the operating system trusts that authority (on Linux the system trust store, or `SSL_CERT_FILE`).
4. **"… with a response this version of the CLI cannot read"** (any command), **"… that this version of the Kyberware
   CLI cannot read"** (`stats`, `watch`) or **"… which this version of the Kyberware CLI does not know"**
   (`webhooks test`): install the CLI release that matches the server ([Upgrade](#upgrade)).
5. **The releases do not match:** `This CLI client is too old for this server.`,
   `This server is too old for this CLI client.` or `The server does not have this operation.` Install the CLI client of
   the server's release ([Upgrade](#upgrade)).
   - If the releases match, a proxy removes the header `Kyberware-Api-Version` from the answers of the control plane.
     Change the proxy so that it keeps this header. With `--verbose`, the CLI client says that the header is missing.
   - The CLI client examines this header in each answer that it reads. A command that only makes a change, for example
     `keys create`, can thus work with an older server.
6. **Single sign-on fails:** check the redirect address and its port (`--port`), the audience and the claims
   ([What the identity provider needs](#what-the-identity-provider-needs)). Over SSH use `--no-browser` or `--device`.
7. **Windows PowerShell 5.1:** save binary output with `-o <file>`, never with `>`; sign in with
   `Get-Content key.txt | kyberware login --with-token` instead of `<`; keep the parentheses around
   `ConvertFrom-Json`; generate completion scripts from their own shell.
8. **`links rules edit <link>` returns at once** with "The editor returned at once…": Windows 11 Notepad hands the
   file to a window that is already open. Close Notepad, or set `KYBERWARE_EDITOR` to an editor that waits, for
   example `code --wait`.
9. **macOS or Windows blocked the program:** see [Verify the download](#verify-the-download).
10. **Start over:** `kyberware logout --all`, then delete the configuration directory.
