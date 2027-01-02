# Kyberware CLI

**Audience:** persons who manage short links in a terminal, authors of scripts, and system administrators.

The CLI client `kyberware` manages a Kyberware server through the management API (`/api/v1/*`). It runs on Windows,
Linux, and macOS. Its only language is English.

**Prerequisites:**

- The address of a Kyberware server. The CLI client must reach this address over HTTPS, usually on TCP port 443.
- An API key, or an account for [single sign-on](#single-sign-on).
- A CLI client of the same release as the server ([Upgrade](#upgrade)).

**Terms:** the commands and the messages use four words of their own. This manual uses them too:

| Word | Meaning |
|---|---|
| server | One Kyberware installation: the control plane and its edge nodes. |
| workspace | A tenant: a separate part of the server with its own domains, apps, short links, and API keys. |
| template | A campaign: a named set of values that the server copies into a new short link. |
| install | An app installation: one copy of an app on one device, or one browser that uses the Web SDK. |

**Contents:**

- [Install](#install) and [Verify the Download](#verify-the-download)
- [Sign In](#sign-in) and [Single Sign-On](#single-sign-on)
- [First Steps](#first-steps): from a new server to a short link
- [Profiles and Credentials](#profiles-and-credentials): several servers, credential stores, environment variables
- [Move from Firebase Dynamic Links](#move-from-firebase-dynamic-links)
- [Commands](#commands): each command, with examples
- [Output Formats and Scripting](#output-formats-and-scripting) and [Exit Codes](#exit-codes)
- [Shell Completion](#shell-completion)
- [Troubleshooting](#troubleshooting)

## Install

Each release has one archive for each system:

| System | Archive |
|---|---|
| Windows x64 | `kyberware-cli-<version>-windows-x64.zip` |
| Windows Arm64 | `kyberware-cli-<version>-windows-arm64.zip` |
| Linux x64 | `kyberware-cli-<version>-linux-x64.tar.gz` |
| Linux Arm64 | `kyberware-cli-<version>-linux-arm64.tar.gz` |
| macOS Intel | `kyberware-cli-<version>-macos-x64.tar.gz` |
| macOS Apple silicon | `kyberware-cli-<version>-macos-arm64.tar.gz` |

- **Content:** the program `kyberware` (`kyberware.exe` on Windows), `LICENSE`, `NOTICE`, and `THIRD-PARTY-NOTICES.txt`.
- **Size:** the archive has 42 to 45 MB, and the program has 108 to 125 MB.
- **.NET:** the program contains the .NET runtime, so you do not install .NET. The release notes name its version.
- **Systems:** the program runs on the
  [systems that .NET 11 supports](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md).
- **Linux:** the program needs glibc and OpenSSL (`libssl`). It does not run on Alpine Linux or on another system with
  musl. The keyring needs `secret-tool` (on Debian and Ubuntu, the package `libsecret-tools`).

### Install on Linux or macOS

**Prerequisites:** bash or zsh, `curl`, `tar`, and the right to use `sudo`.

1. Open a terminal in an empty directory.
2. Set the release, your system, and your processor. `os` is `linux` or `macos`, and `arch` is `x64` or `arm64`:

```sh
version=1.0.0-a3
os=linux
arch=x64
```

3. Download the archive and its Sigstore bundle:

   ```sh
   archive="kyberware-cli-$version-$os-$arch.tar.gz"
   base="https://github.com/MAGORS-organisation/Kyberware.NET/releases/download/v$version"
   curl -fsSLO "$base/$archive"
   curl -fsSLO "$base/$archive.sigstore.json"
   ```

   > **WARNING — Replaced Program:** A program that somebody replaced can steal your API keys. Do step 4 before you
   > unpack the archive.
4. Verify the archive ([Verify the Download](#verify-the-download)).
5. Unpack the archive: `tar -xzf "$archive"`.
6. Install the program. A new Mac can be without the directory `/usr/local/bin`, so the first command makes it:

   ```sh
   sudo mkdir -p /usr/local/bin
   sudo install -m 0755 "kyberware-cli-$version-$os-$arch/kyberware" /usr/local/bin/kyberware
   ```
7. **Verification:** Run `kyberware --version`. The output must be the release that you downloaded.

**Without `sudo`:** do these steps in place of step 6. They install the program only for your account.

1. Install the program:

   ```sh
   mkdir -p ~/.local/bin
   install -m 0755 "kyberware-cli-$version-$os-$arch/kyberware" ~/.local/bin/kyberware
   ```
2. Add `~/.local/bin` to your `PATH`, if it is not there. In zsh, the default shell of macOS:

   ```sh
   echo 'export PATH="$HOME/.local/bin:$PATH"' >> ~/.zshrc
   ```

   In bash:

   ```sh
   echo 'export PATH="$HOME/.local/bin:$PATH"' >> ~/.bashrc
   ```
3. Open a new terminal.
4. Do step 7 of the procedure above.

### Install on Windows

**Prerequisites:** Windows PowerShell 5.1 or PowerShell 7.

1. Open PowerShell in an empty directory.
2. Set the release and your processor. `$arch` is `x64` or `arm64`:

```powershell
$version = '1.0.0-a3'
$arch = 'x64'
```

3. Download the archive and its Sigstore bundle:

   ```powershell
   $archive = "kyberware-cli-$version-windows-$arch.zip"
   $base = "https://github.com/MAGORS-organisation/Kyberware.NET/releases/download/v$version"
   $ProgressPreference = 'SilentlyContinue'
   Invoke-WebRequest "$base/$archive" -OutFile $archive -UseBasicParsing
   Invoke-WebRequest "$base/$archive.sigstore.json" -OutFile "$archive.sigstore.json" -UseBasicParsing
   ```

   `$ProgressPreference` switches the progress bar off. In Windows PowerShell 5.1, this bar makes the download very
   slow.

   > **WARNING — Replaced Program:** A program that somebody replaced can steal your API keys. Do step 4 before you
   > unpack the archive.
4. Verify the archive ([Verify the Download](#verify-the-download)).
5. Unpack the archive. The directory of the program is the same for each release:

   ```powershell
   $dir = "$env:LOCALAPPDATA\Programs\Kyberware"
   Expand-Archive $archive -DestinationPath $dir -Force
   ```

   > **CAUTION — Damaged `Path`:** Other commands can damage the `Path` of your account. `$env:Path` also has the
   > entries of the computer, and `[Environment]::SetEnvironmentVariable` replaces an entry such as `%USERPROFILE%` with
   > its value. Use exactly the commands of step 6.
6. Add the directory to the `Path` of your account:

   ```powershell
   $path = (Get-Item 'HKCU:\Environment').GetValue('Path', '', 'DoNotExpandEnvironmentNames')
   $entries = @($path -split ';' | Where-Object { $_ })
   if ($entries -notcontains $dir) {
       Set-ItemProperty 'HKCU:\Environment' -Name Path -Value (($entries + $dir) -join ';') -Type ExpandString
       [Environment]::SetEnvironmentVariable('KyberwarePathChanged', '1', 'User')
       [Environment]::SetEnvironmentVariable('KyberwarePathChanged', $null, 'User')
   }
   ```

   The variable `KyberwarePathChanged` only tells Windows that the environment changed.
7. Open a new terminal.
8. **Verification:** Run `kyberware --version`. The output must be the release that you downloaded.

### Upgrade

Use the CLI client that has the same release as your server. The CLI client does not look for a new release itself.

1. Find the release of your server. The API does not show it.
   - With Docker Compose, read `KYBERWARE_VERSION` in `deploy/.env`.
   - With Helm, read the image tag of the pods.
   - If you cannot read these places, ask the administrator of the server.
2. Do the steps of [Install](#install) with this release. The new program replaces the old one. Your configuration and
   your credentials stay.
3. **Verification:** Run `kyberware status`. The first line must have the release from step 1, and your workspace.

If the releases are different, a command can stop with one of these messages:

| Message | Exit code | Remedy |
|---|---|---|
| `This CLI client is too old for this server.` | 5 | Install the CLI client that the message names. |
| `This server is too old for this CLI client.` | 1 | Upgrade the server first, or install the CLI client of its release. |

Some commands do not notice the difference, for example `keys create`. Thus always compare the releases.

### Uninstall

> **WARNING — Valid API Key:** `kyberware logout` deletes an API key only from your computer. A person who has a copy
> can still use this key. If you do not use the key in a different place, do step 1.

1. Revoke the API key: `kyberware keys revoke <key>`. This command needs the role `owner`. If you have a different role,
   ask an owner of your workspace.
2. Sign out of each profile: `kyberware logout --all`.
3. Delete the program: `/usr/local/bin/kyberware`, `~/.local/bin/kyberware`, or the directory
   `%LOCALAPPDATA%\Programs\Kyberware`.
4. Delete the configuration directory ([Profiles and Credentials](#profiles-and-credentials)).
5. Remove the [completion script](#shell-completion) from your shell, if you added it.
6. Remove the directory of the program from the `Path` of your account. Do this step only on Windows:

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
7. Open a new terminal.
8. **Verification:** Run `kyberware --version`. The shell must not find the command.

### From Source

**Prerequisites:** the .NET SDK 11, and a copy of the repository. For an archive, also Python 3.12.

- **Run the CLI client:** write `dotnet run --project src/Kyberware.Cli --` in place of `kyberware`, for example
  `dotnet run --project src/Kyberware.Cli -- --help`. This is the correct CLI client for a server from the same source.
- **Make an archive:** run `python .github/scripts/cli-package.py package --rid linux-x64` with the runtime identifier
  of your system. The archive goes to `artifacts/cli`. The first run downloads about 270 MB of .NET runtime packs.
- **Get the same bytes as the release:** use the same SDK, the same runtime pack, and the same `SOURCE_DATE_EPOCH`. See
  [CONTRIBUTING.md](../CONTRIBUTING.md).

**License:** the CLI client is a part of the Kyberware engine. Its license is the GNU AGPL v3.0 only. The source of each
program is the Git tag of its release.

## Verify the Download

Each archive has a Sigstore bundle (`<archive>.sigstore.json`). Each release also has a list of checksums,
`kyberware-cli-<version>-sha256sums.txt`, and this list has a bundle too.

- **The signature** proves that the workflow `release.yml` of `MAGORS-organisation/Kyberware.NET` built the file on
  GitHub Actions for the tag of this release. The public log of Sigstore (Rekor) has a record of this signature.
- **The checksum** proves that your file is the same as the file in the list of the release.

**Prerequisites:** the directory and the terminal of the installation, because the commands use its variables. For the
signature, also `cosign` 3.1.6 or later
([installation of `cosign`](https://docs.sigstore.dev/cosign/system_config/installation/)).

> **WARNING — Old `cosign`:** Some older versions can accept a file that somebody replaced (GHSA-fx35-mq7g-6g98). Make
> sure that `cosign version` shows 3.1.6 or later.

1. Verify the signature. In bash or zsh:

   ```sh
   cosign verify-blob --bundle "$archive.sigstore.json" \
     --certificate-oidc-issuer https://token.actions.githubusercontent.com \
     --certificate-identity "https://github.com/MAGORS-organisation/Kyberware.NET/.github/workflows/release.yml@refs/tags/v$version" \
     "$archive"
   ```

   In PowerShell, write the command in one line:

   ```powershell
   cosign verify-blob --bundle "$archive.sigstore.json" --certificate-oidc-issuer https://token.actions.githubusercontent.com --certificate-identity "https://github.com/MAGORS-organisation/Kyberware.NET/.github/workflows/release.yml@refs/tags/v$version" $archive
   ```

   `--certificate-identity` has the tag of the release, so `cosign` refuses a signature of a different release.
2. Download the list of checksums. In bash or zsh:

   ```sh
   curl -fsSLO "$base/kyberware-cli-$version-sha256sums.txt"
   ```

   In PowerShell:

   ```powershell
   Invoke-WebRequest "$base/kyberware-cli-$version-sha256sums.txt" -OutFile "kyberware-cli-$version-sha256sums.txt" -UseBasicParsing
   ```
3. Compare the checksum. On Linux:

   ```sh
   grep "  $archive\$" "kyberware-cli-$version-sha256sums.txt" | sha256sum -c
   ```

   On macOS:

   ```sh
   grep "  $archive\$" "kyberware-cli-$version-sha256sums.txt" | shasum -a 256 -c
   ```

   In PowerShell:

   ```powershell
   $line = Get-Content "kyberware-cli-$version-sha256sums.txt" | Where-Object { $_.EndsWith("  $archive") }
   $hash = (Get-FileHash -Algorithm SHA256 $archive).Hash
   if ($line -and $line.Split(' ')[0] -eq $hash) { 'The checksum matches.' } else { 'The checksum does NOT match.' }
   ```
4. **Verification:** Look at the output. Step 1 must print `Verified OK`. Step 3 must print the name of the archive with
   `OK`, or `The checksum matches.` in PowerShell. If a check fails, delete the archive.

To verify the list of checksums too, download its bundle `kyberware-cli-$version-sha256sums.txt.sigstore.json`. Then do
step 1 with this bundle and the list.

### If Your System Blocks the Program

The program for macOS has only an ad-hoc signature, without a Developer ID and without a notarization. The program for
Windows has no Authenticode signature. Thus the system can block the first start after a download with a browser.

> **WARNING — Unknown Program:** The steps below switch a protection of your system off for one file. First verify the
> signature of the archive.

- **macOS:** run `xattr -d com.apple.quarantine ./kyberware`, or select System Settings › Privacy & Security › Open
  Anyway. macOS does not block a file that you downloaded with `curl`.
- **Windows:** run `Unblock-File .\kyberware.exe`. If you see "Windows protected your PC", you can also select More info
  › Run anyway. If Smart App Control is on, Windows can block the program, and it permits no exception for one program.

**Verification:** Run the program again with `--version`. It must show its release.

## Sign In

You sign in with an API key or, if your server offers it, with [single sign-on](#single-sign-on). The CLI client checks
the credential with the server, and then stores it ([Profiles and Credentials](#profiles-and-credentials)).

**Address of the server:** `--server` needs the address of the control plane:

| Installation | Address |
|---|---|
| Docker Compose | The custom domain, for example `https://go.example.com`. |
| Helm with `ingress.exposeControlOnHost: true` (the default) | The custom domain. |
| Helm with `ingress.controlHost`, for example with `values-production.yaml` | This host. |
| Quick Start (local development) | `http://localhost:8081`. The port 8080 belongs to the edge node. |

The examples in this manual use `https://kyberware.example.com`. Write the exact address of your server, because the CLI
client does not follow a redirect.

> **WARNING — Readable Credential:** With an `http://` address, other persons in the network can read your API key. Use
> `https://` for each server that is not on your own computer.

1. Start the command. Without `--server`, it uses the address of the profile, or asks you for it:

   ```sh
   kyberware login --server https://kyberware.example.com
   ```
2. Type `n` if you see this question:
   `This server offers single sign-on. Sign in with your browser instead of an API key?`
3. Paste the API key after `API key:`. The terminal does not show it.
4. **Verification:** Run `kyberware whoami`. It must show your server, your workspace, and your key.

> **WARNING — Loss of Access:** `kyberware logout` deletes the stored API key, and it does not ask first. No command
> shows this key again. Before you sign out, make sure that you have a copy of the key.

`kyberware logout` signs out of one profile, and `kyberware logout --all` signs out of all profiles. Your API key stays
valid on the server until an owner [revokes](#keys) it.

**API key from a file:** the CLI client refuses an API key as an argument, because other programs and the history of the
shell can show it. The option `--with-token` reads the key from standard input. In bash or zsh:

```sh
kyberware login --server https://kyberware.example.com --with-token < key.txt
```

In PowerShell, which has no `<` for a file:

```powershell
Get-Content key.txt | kyberware login --server https://kyberware.example.com --with-token
```

**Scripts and CI:** a script needs no sign-in. Set the server and the API key in the environment. The CLI client does
not store this key, and uses it in place of a stored credential. In bash or zsh:

```sh
export KYBERWARE_SERVER=https://kyberware.example.com
export KYBERWARE_API_KEY=…
kyberware status --json
```

In PowerShell:

```powershell
$env:KYBERWARE_SERVER = 'https://kyberware.example.com'
$env:KYBERWARE_API_KEY = '…'
kyberware status --json
```

### Single Sign-On

If your server has an identity provider, you can sign in with your own account in place of an API key.

> **WARNING — Access for Another Person:** The server names the identity provider and the audience of your sign-in. A
> server that is not yours can use them to get access to your server. Use only the address that your server operator gave
> you, also if the CLI client asks no question.

```sh
kyberware login --server https://kyberware.example.com --sso
```

| Command | How you sign in |
|---|---|
| `kyberware login --sso` | In your browser. The identity provider sends its answer to `http://127.0.0.1:<port>/callback`. |
| `kyberware login --no-browser` | In a browser on any computer, for example when you work in an SSH session. The command prints the address that you open. Then you paste the address on which the browser ends. |
| `kyberware login --device` | On a different device, with a code. The identity provider must permit this. |
| `kyberware login --port <port>` | In your browser, with an answer on this port (1024 to 65535). Use it for an identity provider that needs a fixed redirect address. |

The last three options and `--audience` include `--sso`. The option `--credential-store file` keeps the session
in a file and not in the keyring.

The CLI client renews the session for as long as the identity provider permits it. `kyberware logout` also ends the
session at the identity provider, if the provider has a revocation endpoint.

**The question about the audience:** a token has an audience, and each server with this audience accepts the token. If the
audience is the address that you gave with `--server`, the CLI client does not ask. For a different audience, the CLI
client shows the server, the identity provider, the client ID, and the audience. Then it asks:
`The server gets a token that each server with this audience accepts. Do you want to sign in to this server?`

> **WARNING — Access for Another Person:** The server chooses the audience. If the address is not the address of your
> server, its operator gets a token that your server accepts. Before you type `y`, compare the address and the audience
> with the values of your server operator.

- **Default answer:** no. The sign-in then ends with exit code 130, and the server gets no token.
- **Next sign-in:** the profile keeps your answer. The CLI client asks again after a change of the server, the identity
  provider, the client ID, or the audience.
- **Answer in the command:** `--audience` has the audience that your server operator gave you. If the server names a
  different audience, the sign-in ends with exit code 5. `--yes` does not answer this question:

  ```sh
  kyberware login --server https://kyberware.example.com --device --audience 6f0a1f5e-3c5f-4a55-9c55-0a1b2c3d4e5f
  ```

- **Without a terminal for the answer:** the sign-in needs `--audience`. Without it, the sign-in ends with exit code 2.

The CLI client sends a new token to the server only if the `aud` of the token has the audience of the server. Otherwise,
the command ends with exit code 4. When the CLI client renews a session, it compares with the audience of your last
sign-in. Thus sign in again after your server operator changes the audience.

A sign-in makes these connections. Your computer must reach the identity provider, and not only the server.

| From | To | Content |
|---|---|---|
| CLI client | Server | `GET /api/v1/auth/config`: the identity provider, the client ID, and the audience. |
| CLI client | Identity provider | `GET <authority>/.well-known/openid-configuration`. |
| Browser | Identity provider | Your sign-in. The answer goes to `http://127.0.0.1:<port>/callback?code=…`, or you paste it. |
| CLI client | Identity provider | Token endpoint: the code and the PKCE verifier, for an access token and a refresh token. Later, the refresh token for a new access token. |
| CLI client | Identity provider | With `--device`: the device endpoint, and then the token endpoint. |
| CLI client | Server | Each request, with `Authorization: Bearer <access token>`. |
| Server | Identity provider | The signing keys, for the check of the access token. |
| CLI client | Identity provider | With `kyberware logout`: the revocation endpoint. |

### What the Identity Provider Needs

**Audience:** administrators of the identity provider and of the server.

- **Client:** a public client without a client secret (also called a native application). Its ID is the `ClientId` of
  the server. The server publishes one client ID, and each interactive client uses it.
- **Grants:** the authorization code flow with PKCE (`S256`), and refresh tokens. `kyberware login --device` also needs
  the device authorization grant (RFC 8628).
- **Redirect address:** `http://127.0.0.1/callback` with any port (RFC 8252). If the identity provider needs a fixed
  port, register `http://127.0.0.1:<port>/callback`. Your users then sign in with `kyberware login --port <port>`. The
  CLI client never uses `localhost` or an `https` address here.
- **Scopes:** permit the `Scopes` of the server, by default `openid`, `profile`, and `email`. Also permit
  `offline_access` if the identity provider needs it for a refresh token. The CLI client asks for `offline_access` only
  if the discovery document names it.
- **Access tokens:** signed JWTs with the `token_type` Bearer. Opaque tokens, encrypted tokens, and DPoP do not work.
- **Audience:** `aud` must have the `Audience` of the server. The CLI client sends this value in the parameter
  `audience`. If the identity provider ignores it, add an audience mapper, or add an API scope to `Scopes`.
- **Value of the audience:** use the address that your users give with `--server`, for example
  `https://kyberware.example.com`. Then no other server accepts the token, and the CLI client asks no question about the
  audience. Give each server its own audience. After a change of the audience, each user must sign in again.
- **Microsoft Entra ID:** an access token of version 2.0 has the application ID of the API as its `aud`. Register one API
  for each Kyberware server, set `Audience` to its application ID, and add one of its scopes to `Scopes`. Give this ID to
  your users: the CLI client asks about it at the first sign-in, and `--audience <application ID>` answers the question.
- **Claims:** the access token has `kyberware_tenant`, the slug or the ID of the workspace. It also has
  `kyberware_role`: `owner`, `admin`, `editor`, or `viewer`. If `sub` is a GUID, the audit log shows it as the actor.
  Otherwise, it shows `oid`, for example with Microsoft Entra ID. If neither is a GUID, the audit log shows only that a
  person made the change. All such persons of a workspace then share one request limit.
- **Discovery:** the computers of your users must reach `<authority>/.well-known/openid-configuration`. Thus the host
  name of a container is not sufficient. The document needs an `issuer` that is equal to the authority, an
  `authorization_endpoint`, and a `token_endpoint`. If it has `code_challenge_methods_supported`, this list must have
  `S256`. A `device_authorization_endpoint` and a `revocation_endpoint` (RFC 7009) are optional.
- **Lifetime:** the lifetime of the refresh token decides how long a user stays signed in. A short lifetime of the
  access token is not a problem.

The server has these settings below `Kyberware:Identity:Oidc`:

| Setting | Meaning | Docker Compose | Helm |
|---|---|---|---|
| `Authority` | The issuer address of the identity provider. An empty value switches single sign-on off. | `KYBERWARE_OIDC_AUTHORITY` | `control.config.oidc.authority` |
| `ClientId` | The ID of the public client. | `KYBERWARE_OIDC_CLIENT_ID` | `control.config.oidc.clientId` |
| `Audience` | The value that `aud` must have in each access token. We recommend the address that your users give with `--server`. Without a value, the CLI client refuses single sign-on. | `KYBERWARE_OIDC_AUDIENCE` | `control.config.oidc.audience` |
| `RequireHttpsMetadata` | By default `true`. Use `false` only in a local test. | — | `control.config.oidc.requireHttpsMetadata` |
| `Scopes` | By default `openid`, `profile`, and `email`. | — | — |
| `TenantClaim` | The name of the claim for the workspace, by default `kyberware_tenant`. | — | — |
| `RoleClaim` | The name of the claim for the role, by default `kyberware_role`. With a different name, `kyberware whoami` cannot show the role. | — | — |
| `DefaultTenant` | The workspace for a token without a claim for the workspace. | — | — |

- **A setting without a variable or a Helm value:** set it in the environment of the control plane, for example
  `Kyberware__Identity__Oidc__TenantClaim` ([Change a Setting](../README.md#change-a-setting)).
- **More scopes:** an entry in `Scopes` adds a scope, and you cannot remove the three defaults. For example,
  `Kyberware__Identity__Oidc__Scopes__0=api://kyberware` gives `openid profile email api://kyberware`.
- **Network policy:** if the Helm value `networkPolicy.control.restrictEgress` is `true`, the control plane needs an
  entry for the identity provider in `networkPolicy.control.extraEgress`.
- **First owner:** single sign-on does not create a workspace. The first owner signs in with the bootstrap owner key
  ([Replace the Bootstrap Owner Key](../README.md#replace-the-bootstrap-owner-key)).

**Verification:** Run `kyberware login --sso`, and then `kyberware whoami`. The output must show the account, the
workspace, and the role.

## First Steps

This procedure starts with a new server and ends with a short link.

**Prerequisites:**

- A server that runs ([Installation](../README.md#installation)), and the CLI client on your computer.
- An owner key of your own. A new server has only the bootstrap owner key, so first do
  [Replace the Bootstrap Owner Key](../README.md#replace-the-bootstrap-owner-key).
- A DNS record that points your custom domain to the server. Without it, the short links and the association files do
  not answer.

1. Sign in with your owner key:

   ```sh
   kyberware login --server https://kyberware.example.com
   ```
2. Run `kyberware setup`. It asks you for the domain, the app, and the target URL of a short link. It also checks the
   domain, and can create an SDK key.
3. **Verification:** Run `kyberware status`. The steps `Domain`, `DNS check`, and `First link` must have the sign `✓`.
   Open the short link in a browser. It must show the page of the target URL.

These commands do the work of step 2 without questions:

```sh
kyberware domains add go.example.com --default
kyberware domains verify go.example.com --wait
kyberware apps add ios com.example.shop --team-id ABCDE12345 --store-id 123456789
kyberware links create https://example.com/autumn --slug autumn --app com.example.shop
kyberware links test autumn
```

If the first command shows a DNS TXT record, publish this record before you run the second command.

## Profiles and Credentials

A profile is a server with its credential. `kyberware login` creates it.

### Configuration Directory

| System | Directory |
|---|---|
| Windows | `%APPDATA%\Kyberware` |
| macOS | `~/Library/Application Support/Kyberware` |
| Linux | `$XDG_CONFIG_HOME/kyberware`, or `~/.config/kyberware` |

The variable `KYBERWARE_CONFIG_DIR` sets a different directory. The file `config.json` in it has the profiles, but no
secret. You need no backup of this directory: if you lose it, sign in again. Keep your API key in safe storage for this,
because no command shows it again.

### Several Servers

```sh
kyberware login --profile staging --server https://staging.example.com
kyberware profile list
kyberware profile use staging
kyberware profile remove staging
```

- **Name:** 1 to 64 lowercase letters, digits, `-`, and `_`. The first character is a letter or a digit.
- **Current profile:** each command uses it. The first profile becomes the current one automatically.
  `kyberware profile use <name>` selects a different one, and `kyberware profile list` marks it with `*`.
- **One command:** `--profile` or `KYBERWARE_PROFILE` selects a profile for one command. An option has priority over an
  environment variable, and a variable has priority over `config.json`.
- **Protection:** the CLI client sends a stored credential only to the server of its profile. With a different
  `--server` or `KYBERWARE_SERVER`, the command ends with exit code 2.
- **Removal:** `kyberware profile remove <name>` deletes the profile and its stored credential. It asks first.

### Credential Stores

`kyberware login --credential-store <keyring|file>` selects the store. The default is `keyring`.

| Store | Place of the credential |
|---|---|
| `keyring` on Windows | Windows Credential Manager, target `Kyberware:<profile>` |
| `keyring` on macOS | The login keychain, service `Kyberware`, account `<profile>` |
| `keyring` on Linux | The Secret Service through `secret-tool`, attributes `service=Kyberware` and `profile=<profile>` |
| `file` | `<config dir>/credentials/<profile>`. Only the owner can read it (mode 0600, or an access control list on Windows). |

A session of single sign-on has the entries `<profile>.oidc` and `<profile>.oidc-1` to `<profile>.oidc-8`.

| Situation | Effect | Remedy |
|---|---|---|
| The system has no keyring. Examples are Linux without a D-Bus session or without `secret-tool`, and Windows without a loaded user profile. | `kyberware login` uses the store `file` and shows a warning. | No action is necessary. |
| The keyring is locked, for example in an SSH session to a macOS or Linux desktop. | `kyberware login` cannot store the credential. | Unlock the keyring, or add `--credential-store file`. |
| The credential of the profile is in a keyring that this session does not reach. | Each command that needs it ends with exit code 4. | Run the command in a desktop session, or set `KYBERWARE_API_KEY`. |
| A session of single sign-on is in a keyring. | The CLI client renews it only in this keyring, and never in a file. | For a session without the keyring, sign in with `--credential-store file`. |

### Environment Variables

| Variable | Effect |
|---|---|
| `KYBERWARE_SERVER` | The server, if you do not give `--server`. |
| `KYBERWARE_PROFILE` | The profile, if you do not give `--profile`. |
| `KYBERWARE_API_KEY` | An API key for this command. The CLI client does not store it, and uses it in place of a stored credential. |
| `KYBERWARE_CONFIG_DIR` | The configuration directory. |
| `KYBERWARE_EDITOR` | The editor of `kyberware links rules edit <link>`. Without it, the CLI client uses `VISUAL`, then `EDITOR`, and then `notepad.exe` on Windows or `vi` on other systems. |
| `NO_COLOR` | Each value that is not empty switches the colors off. |
| `TERM=dumb` | No colors, and no movement of the cursor. |
| `HTTPS_PROXY`, `NO_PROXY` | The proxy for the server and the identity provider, and the hosts that do not use it. |

## Move from Firebase Dynamic Links

**Audience:** persons who manage the links, and the developers of the apps that open them.

Google ends Firebase Dynamic Links on January 11, 2027. After this date, each Dynamic Link answers HTTP `404`, also on a
custom domain. `kyberware links import <file> --from firebase` creates your links again from the export of Google
Takeout.

- **Custom domain:** its links keep their addresses. You point its DNS record to Kyberware after the import.
- **`page.link` domain:** it belongs to Google, and you cannot keep it. Its links get new addresses on a domain of your
  own.

**Prerequisites:**

- A Google Account that owns the Firebase project.
- The server and the CLI client of the same release, `1.0.0-a3` or later. An older control plane refuses a slug of
  exactly 8 letters or digits. For a link with a forced redirect, it gives an installed app no deep link.
- An API key with the role `admin` or `owner`. If the key has scopes, it needs `links:read`, `links:write`,
  `domains:read`, `domains:write`, `apps:read`, and `apps:write`.
- The right to change the DNS records of your domain.

Do these procedures in this order, and complete them before January 11, 2027:

1. Read the [limits](#limits-of-the-import).
2. [Export the links from Google](#export-the-links-from-google).
3. [Prepare your workspace](#prepare-your-workspace).
4. [Check and import the files](#check-and-import-the-files).
5. [Change the addresses](#change-the-addresses).

### Limits of the Import

- **Path before the slug:** `https://links.example.com/share/abcd` becomes `https://links.example.com/abcd`. Redirect
  the old address in your proxy. An installed app that opens the old address gets no deep link.
- **Same slug:** Kyberware ignores upper and lower case, and the path before the slug. If two rows then have the same
  slug, the command refuses both. Keep one of them in the file.
- **Reserved slugs:** the server refuses some slugs, for example `admin`, `api`, and `static`. [`links`](#links) has the
  list. Change the last part of the address in the column `Short link`.
- **Deferred deep links:** they need the [consent mode](../README.md#consent-modes) `full` and the consent of the
  visitor. The default is `aggregate_only`, and no short link then has a deferred deep link. An installed app gets its
  deep link in each consent mode.
- **Fallback links:** if a platform has a fallback link (`ifl` or `afl`), a phone without the app opens this page and
  not the store. Thus this platform has no deferred deep link. The same is true for an iOS app without a known address
  in the App Store. A desktop fallback link (`ofl`) has no effect on phones.
- **Forced redirects:** if a link with a forced redirect goes to the App Store, an iPhone opens the App Store directly.
  The visitor sees a claim code only in an in-app browser.
- **Android:** a visitor without the app sees the interstitial before Google Play.
- **Dry run:** it does not find a slug that is in use, a host without a DNS record, or a link with too much data (about
  2.7 kB). It also does not find a title or an Open Graph text above 2,048 characters, a description above 4,000, or a UTM
  parameter above 255. The import then reports this row as `failed`, creates the other links, and ends with exit code 5.

### Export the Links from Google

> **WARNING — Data Loss:** On January 11, 2027, Google marks the data of your links for deletion. Do this procedure
> before this date, for each Firebase project.

1. Open Google Takeout as [Google's guide](https://firebase.google.com/support/guides/export-dynamic-links) describes.
2. Select the links of your apps and of the REST API under **Advanced**. Without this selection, the export has only the
   links from the Firebase console.
3. Create the export. Google can need one day for it.
4. Unpack the archive that you get from Google.
5. **Verification:** Look at the content of the archive. It must have one CSV file for each domain of your links.

### Prepare Your Workspace

> **WARNING — Links Offline:** The command of step 1 can tell you to point the domain to Kyberware. Before the import,
> Kyberware answers HTTP `404` for each of your links. If the domain serves your Dynamic Links now, do not change its
> DNS record before you [change the addresses](#change-the-addresses).

1. Add the domain that will serve the short links:

   ```sh
   kyberware domains add go.example.com
   ```
2. Publish the DNS TXT record, if the command shows one. This record does not change where the domain points.
3. Run `kyberware domains verify go.example.com`, if you published a record. The ownership check must pass. The other
   checks can fail until the domain points to Kyberware.
4. Register your apps, and pair them with the domain:

   ```sh
   kyberware apps add ios com.example.shop --team-id ABCDE12345 --store-id 123456789 --custom-scheme shop --domain go.example.com
   kyberware apps add android com.example.shop --fingerprint <sha256> --domain go.example.com
   ```
5. Set the consent mode `full`, if you need deferred deep links. This command needs the role `owner`. A key with scopes
   also needs `tenants:read` and `tenants:write`:

   ```sh
   kyberware workspace edit --consent-mode full
   ```
6. **Verification:** Run `kyberware domains list` and `kyberware apps list`. The lists must have your domain and your
   apps.

### Check and Import the Files

Do this procedure for each CSV file. For steps 1 to 5 alone, an API key with the role `editor` and the scopes
`links:write` and `domains:read` is sufficient. Without `apps:read`, the command cannot check your apps. Without
`links:read`, it cannot find the links of an interrupted import.

1. Check the file. This command creates no link:

   ```sh
   kyberware links import links.csv --from firebase --domain go.example.com --dry-run --report check.ndjson
   ```

   `--domain` names the domain that serves the short links in Kyberware. You can omit it if your workspace has the
   domain of the file.
2. Read the warnings. They name the values that Kyberware does not import, unknown columns, and apps that are not
   registered.
3. Correct each row that the command shows as `invalid`. With such a row, the command ends with exit code 5.

   > **CAUTION — Lost Report:** The report connects each old address with the new one, and an interrupted import needs
   > it. Use a new file name for each run, and do not add `--force`.
4. Import the file:

   ```sh
   kyberware links import links.csv --from firebase --domain go.example.com --tag firebase --report import.ndjson
   ```
5. Keep the report. It has the old address in `ref` and the new one in `short_url`. `detail` names the values that
   Kyberware did not import.
6. Test some short links for each platform:

   ```sh
   kyberware links test <slug> --preset iphone-safari
   kyberware links test <slug> --preset android-chrome
   kyberware links test <slug> --preset desktop
   ```
7. **Verification:** Look at the last lines of step 4. The number of created links must be the number of rows in the
   file. If a row failed, correct it, and import the file again with `--resume import.ndjson` and a new report.

### Change the Addresses

1. Create an SDK key for each app:

   ```sh
   kyberware apps sdk-keys create ios:com.example.shop
   kyberware apps sdk-keys create android:com.example.shop
   ```
2. Add the SDK, the SDK key, and the domain of the new short links to your app. See the [iOS SDK](../sdk/ios/README.md)
   and the [Android SDK](../sdk/android/README.md).
3. Release this version of your app. A version with only the Firebase SDK cannot read the new short links.
4. Wait until your users have the new version, but not longer than January 10, 2027.
5. Configure your proxy for the custom domain ([Add a Custom Domain](../README.md#add-a-custom-domain)). Do not change
   the DNS record yet. Without a custom domain, omit steps 5 to 7.

   > **WARNING — Links Offline:** After step 6, Firebase does not answer on the custom domain anymore. Do step 6 only
   > after you imported all files of this domain, and only if the proxy serves the domain.
6. Point the DNS record of the custom domain to Kyberware.
7. Restart the proxy, if it gets its certificates automatically, for example Caddy with
   `docker compose restart caddy`. Caddy can get the certificate only after step 6. Without a restart, it can wait for
   up to one day before it tries again.
8. Replace each `page.link` address with the new address from the report, for example on web pages and in QR codes.
9. **Verification:** Run `kyberware domains verify <domain>`. Each check must pass. Then open some short links on a
   phone with the app, and on a phone without it. Each short link must open the correct content.

### Special Cases of the Import

- **Interrupted import:** run the command that the error message names, and add `--report` with a new file name. The
  command looks for each short link with the earlier result `unknown`. It sends only the rows that have no short link.
- **Deep link with a host that has no DNS record:** Kyberware refuses this row. Write a web page into the column
  `Desktop fallback link (ofl)`. If the link has no app or no store page for a platform, also write a web page into the
  fallback link of this platform. Then import the file again with `--resume`.
- **File from a spreadsheet program:** the command needs commas between the values. In a region with a decimal comma,
  Excel writes semicolons. Save the file with a different program, for example Google Sheets or LibreOffice.
- **New links after the export:** your app can make Dynamic Links until January 11, 2027. Export the links again, and
  give the newest report to `--resume`. The command then imports only the links that this report does not have. The new
  report also has the links of the earlier runs:

  ```sh
  kyberware links import links.csv --from firebase --domain go.example.com --tag firebase --resume import.ndjson --report import2.ndjson
  ```

### Fields of the Export

The import puts the fields of the export into these places:

| Field of the export | In Kyberware |
|---|---|
| Short link | The slug: the last part of the path, in lower case. |
| Deep link (`link`) | The target URL. For a link with an app, also the deep link path. |
| Desktop fallback link (`ofl`) | The target URL, in place of the deep link. |
| iOS bundle ID (`ibi`), Android package name (`apn`) | The routing rules `app-ios` and `app-android`. |
| iOS app store ID (`isi`), iTunes connect `at`, `ct`, `mt`, `pt` | The App Store address in `app-ios`. A link with an iOS fallback link does not use it. |
| iOS fallback link (`ifl`), Android fallback link (`afl`) | The web page for a phone without the app, in place of the store. |
| Enable forced redirect? (`efr`) | `interstitial: never` in `app-ios`, if this rule goes to the App Store. |
| iOS custom scheme (`ius`) | Not in the short link. The command compares it with the custom scheme of the registered app. Without a registered app, the report names it as not imported. |
| Social title, description, image link (`st`, `sd`, `si`) | The Open Graph metadata. |
| UTM source, medium, campaign, term, content | The UTM parameters. |
| Link name, Creation timestamp | The title, and a part of the description. |
| Archived? | An archived link is off. `--activate-archived` switches it on. |
| iOS iPad fallback link (`ipfl`), iOS iPad bundle ID (`ipbi`) | Not imported, except if the value for the iPhone is the same. |
| iOS and Android minimum version (`imv`, `amv`) | Not imported, except if the value is `0`. |

## Commands

```
Usage: kyberware <group> <action> [arguments] [options]
```

This section has each command. `login`, `logout`, and `whoami` are in [Sign In](#sign-in), and the commands of `profile`
are in [Several Servers](#several-servers). `--help` shows all options of a command, for example
`kyberware links create --help`.

The examples do not depend on each other or on [First Steps](#first-steps). Write your own names and addresses in place
of the ones with `example.com`.

### Global Options

Each command accepts these options:

| Option | Effect |
|---|---|
| `--profile <name>` | The profile for this command. |
| `--server <url>` | The address of the server. If the profile has a credential, it must be the address of this profile. |
| `--output <format>` | The [output format](#output-formats-and-scripting): `table` (the default), `json`, `yaml`, or `csv`. |
| `--json` | The same as `--output json`. It has priority over `--output`. |
| `--no-color` | No colors. |
| `--verbose` | Writes each request and its status to standard error. It never shows a credential. |
| `--yes` | Answers each confirmation question with yes. |

> **WARNING — Irreversible Data Loss:** You cannot undo a command that deletes, removes, revokes, or erases an object.
> With `--yes`, such a command does not ask you first. Use `--yes` only in a script that you tested.

**Times:** an option accepts a date or an ISO 8601 time, for example `2026-12-31T23:59`.

- **Time zone:** a time without `Z` and without an offset is in the time zone of your computer. This is different from
  the API, which reads such a time as UTC.
- **Date without a time:** it is 00:00 at the start of this day. For example, `--expires-at 2026-12-31` ends a short
  link before December 31. Only `--to` of `stats` includes the complete day.
- **`--from` and `--to` of `links rules add`:** a time needs `Z` or an offset, and a date is 00:00 in UTC.

### Names of Objects

| Object | How you name it |
|---|---|
| Short link | Slug (`autumn`), address (`go.example.com/autumn`), or ID. If more than one domain has the slug, add `--domain <host>`. |
| Short link of any workspace (`abuse quarantine`, `abuse release`) | The number in the column `Link` of `kyberware abuse queue`. The column `ID` has the ID of the report. |
| Template | Name or ID. |
| Domain | Host (`go.example.com`) or ID. |
| App | Bundle ID or package name (`com.example.shop`), or ID. If iOS and Android have the same name, write `ios:com.example.shop` or `android:com.example.shop`. |
| SDK key | Prefix or ID. |
| Webhook | Address, host (`hooks.example.com`), ID, or short ID. |
| Webhook delivery, abuse report | ID or short ID. |
| API key | Name, prefix, or ID. |
| Workspace | Slug, ID, or short ID. |

A short ID is the last 8 characters of an ID. In `links create` and `links edit`, `--app` also accepts a name without
`ios:` or `android:`, and then uses the app of each platform.

### Roles and Scopes

An API key has a role. If it has scopes too, it can do only what the role and the scopes permit together. A person who
uses single sign-on has only a role.

| Action | Lowest role | Scopes |
|---|---|---|
| Show and test short links, show templates and abuse reports | `viewer` | `links:read` |
| Create templates | `editor` | `links:write` |
| Create and import short links | `editor` | `links:write`, `domains:read` |
| Change and delete short links and templates | `editor` | `links:read`, `links:write` |
| Show domains | `viewer` | `domains:read` |
| Add, change, verify, and remove domains | `admin` | `domains:read`, `domains:write` |
| Show apps and SDK keys | `viewer` | `apps:read` |
| Change apps and SDK keys | `admin` | `apps:read`, `apps:write` |
| Show API keys, webhooks, and deliveries | `admin` | `keys:read` |
| Create API keys, export the workspace, erase the data of an install | `owner` | `keys:write` |
| Revoke API keys; add, test, and remove webhooks; send deliveries again | `owner` | `keys:read`, `keys:write` |
| Show statistics | `viewer` | `analytics:read` |
| Show the workspace | `viewer` | `tenants:read` |
| Change the workspace | `owner` | `tenants:read`, `tenants:write` |
| Commands of the [instance operator](#instance-operator) | `owner` | `tenants:write` |

The scopes of a row are sufficient if the command names no other object. A command that finds a domain, an app, a
template, or a short link by its name also needs the scope that shows this object. For example, `links create --app`
also needs `apps:read`.

### Instance Operator

Some commands are for the complete server and not only for one workspace: `abuse queue`, `abuse decide`,
`abuse quarantine`, `abuse release`, and each command of `workspaces`. Only the instance operator can use them. The
server finds the instance operator in this order:

1. The owners of the workspace that `KYBERWARE_INSTANCE_TENANT_ID` names (Helm: `control.config.instanceTenantId`).
2. The owners of the workspace of the bootstrap owner key, while `KYBERWARE_BOOTSTRAP_ENABLED` is `true` (the default).
   Its slug is `default`.
3. With `KYBERWARE_SINGLE_TENANT=true` (Helm: `control.config.singleTenant`), the owners of the only workspace.
4. Nobody.

`KYBERWARE_SINGLE_TENANT=true` is for a server with one workspace. Without `KYBERWARE_INSTANCE_TENANT_ID`, this server
permits no second workspace. `workspaces create` then ends with exit code 5 and this message:
`This server runs in single-workspace mode, which allows only one workspace (deleted ones aside).` For a server with
several workspaces, set `KYBERWARE_INSTANCE_TENANT_ID`.

### `status` and `setup`

| Command | What it does |
|---|---|
| `kyberware status` | Checks the server and your workspace. It shows each step of the setup and each problem. It changes nothing. |
| `kyberware setup` | Asks you for each step of the setup: domain, DNS check, app, first short link, and SDK key. |

- `status` ends with exit code 0 when it can make its report, also when it finds a problem. A script reads
  `needs_attention` from `kyberware status --json`.
- `setup` needs a terminal and the format `table`. Without them, it ends with exit code 2. It shows the secret of the
  SDK key only one time. If you stop it with Ctrl+C, the completed steps stay. Run it again to continue.

### `links`

| Command | What it does |
|---|---|
| `kyberware links list` | Shows the newest 50 short links. `--limit <n>` shows up to 100,000, and `--all` shows each one. The filters are `--search`, `--tag`, `--domain`, `--template`, and `--status`. |
| `kyberware links get <link>` | Shows one short link with its status, tags, and routing rules. |
| `kyberware links create <target-url>` | Creates a short link. Without `--slug`, the server makes a slug of 8 characters. |
| `kyberware links edit <link>` | Changes only the values that you name. |
| `kyberware links versions <link>` | Shows the newest 50 versions of a short link. `--limit <n>` shows up to 500, and `--version <n>` shows one version with all its values. |
| `kyberware links archive <link>` | Switches a short link off. It then answers HTTP `404`. Its slug stays reserved, and its history stays. `kyberware links edit <link> --activate` switches it on again. |
| `kyberware links delete <link>` | Deletes a short link and its history. A new short link can then have its slug. It asks you to type the slug. |

```sh
kyberware links list --tag q4 --status active --limit 20
kyberware links create https://example.com/autumn --slug autumn --title "Autumn campaign" --app com.example.shop --tag q4
kyberware links edit autumn --expires-at 2026-12-31T23:59 --note "Ends with the season"
kyberware links versions autumn
```

- **Target URL:** its host must have a DNS record with a public address. The server refuses each other address (exit
  code 5).
- **Slug:** 3 to 64 characters: letters from `a` to `z`, digits, `-`, and `_`. The server refuses these reserved slugs:
  `abuse`, `abuse-reports`, `admin`, `api`, `assets`, `healthz`, `metrics`, `openapi`, `readyz`, `scalar`, `static`, and
  `_dl`.
- **Status:** `active`, `scheduled`, `expired`, `archived`, or `quarantined`.
- **Apps:** `--app` adds a routing rule with the store address of a registered app. An iOS app needs a store ID or a
  store address for this.
- **Empty value:** in `links edit`, an empty value removes the old one, for example `--expires-at ""` or
  `--template ""`. You cannot remove the target URL. In Windows PowerShell 5.1, write `'""'` in place of `""`. This
  shell does not pass an empty value, and the command then takes the next option as the value.
- **Quarantine:** you cannot change or delete a short link in quarantine. You also cannot delete one with an open abuse
  report.
- **Old versions:** if the server cannot read a value of a version, the command shows a warning. It then shows only who
  made the version, and when.

### `links rules`

| Command | What it does |
|---|---|
| `kyberware links rules show <link>` | Shows the routing rules of a short link. |
| `kyberware links rules edit <link>` | Opens the rules as YAML in your [editor](#environment-variables). With `--file <path>`, it applies a YAML or JSON file without an editor. |
| `kyberware links rules add <link> --then <action>` | Adds a rule before the default rule. The rule needs a condition, for example `--platform`. The action is `web`, `app-or-store`, `store-only`, `app-only`, or `block`. `--position`, `--before`, and `--after` select a different place. |
| `kyberware links rules move <link> <rule-id> --position <n>` | Moves a rule. You can also use `--before` or `--after`. |
| `kyberware links rules remove <link> <rule-id>` | Removes a rule. It asks first. |

```sh
kyberware links rules show autumn --output yaml
kyberware links rules edit autumn
kyberware links rules edit autumn --file rules.yaml
kyberware links rules add autumn --platform android --country SK,CZ --then app-or-store --app com.example.shop
kyberware links rules move autumn android-sk-cz --position 1
```

- The server uses the first rule that matches. The last rule is the default rule, and you cannot remove it.
- If the rules in the editor are not valid, the command shows the problems and this question:
  `Open the editor again to fix them?` Answer no to stop, or close the editor without a change. The command then ends
  with exit code 5, and its message names the file that has your text.
- The output of `kyberware links rules show <link> --output yaml` is a correct file for `--file`. `--file -` reads
  standard input.
- `unknown condition` in the output is a condition that this CLI client does not know. If the server does not know it
  too, it does not apply the rule, except if the rule blocks. `kyberware links test <link>` shows the result.

### `links templates`

A template fills in the values of new short links. The API calls it a campaign.

| Command | What it does |
|---|---|
| `kyberware links templates list` | Shows the templates. |
| `kyberware links templates get <template>` | Shows one template. |
| `kyberware links templates create --name <name>` | Creates a template. |
| `kyberware links templates edit <template>` | Changes only the values that you name. |
| `kyberware links templates delete <template>` | Deletes a template. It asks you to type the name. The short links from this template keep their values. |

```sh
kyberware links templates create --name "Winter sale" --target-url https://example.com/winter --tag winter
kyberware links create --template "Winter sale" --slug winter
```

- If you do not give a value, the new short link gets it from its template. A later change of the template does not
  change the short link.
- If the default rule of a template goes to the target URL of the template, a new short link uses its own target URL
  there. A new target URL of the template also changes this rule.

### `links test`

`kyberware links test <link>` shows where a short link sends a device, with the result of each rule. It counts no click.

```sh
kyberware links test --list-presets
kyberware links test autumn --preset iphone-instagram
kyberware links test autumn --platform android --country SK --channel in_app_ig
```

`--list-presets` needs no sign-in. With `--output csv`, the command writes one row for each rule: `rule_number`,
`rule_id`, `result`, `reason`, and `detail`. In a script, use `reason`, because the text in `detail` can change.

### `links qr`

`kyberware links qr <link>` saves the QR code of a short link. The CLI client gets it from the edge node, at the host of
the short link.

```sh
kyberware links qr autumn
kyberware links qr autumn -o autumn.png --size 512
```

Without `-o`, the file is `<slug>.svg` in the current directory. `--format` is `svg` or `png`, and `--size` is 64 to
2048 pixels (default 512). A PNG file can be smaller, because each square of the code has the same whole number of
pixels. `--force` replaces a file. With the Quick Start, add `--edge-url http://localhost:8080`.

### `links import`

`kyberware links import <file>` creates many short links from a CSV or NDJSON file. For the files of Google, see
[Move from Firebase Dynamic Links](#move-from-firebase-dynamic-links).

1. Check the file. This command creates no short link:

   ```sh
   kyberware links import links.csv --dry-run --report check.ndjson
   ```
2. Correct the rows that are `invalid`.
3. Import the file:

   ```sh
   kyberware links import links.csv --report import.ndjson
   ```
4. **Verification:** Look at the output. It must show the number of created short links, and no row that failed.

If the import stops, the error message has the command that continues it. Add `--report` with a new file name. The
command sends only the rows that did not create a short link:

```sh
kyberware links import links.csv --resume import.ndjson --report import2.ndjson
```

- **Unknown result:** if the connection breaks, the result of a row can be `unknown`. `--resume` then ends with exit
  code 2 and names these rows. Make sure that their short links do not exist, and add `--retry-unknown` to send the rows
  again.
- **Report:** one JSON object for each row, with `row`, `ref`, `status`, `id`, `short_url`, `error`, and `detail`.
  `status` is `created`, `skipped`, `failed`, `invalid`, `unknown`, `not_sent`, or `valid` (only with `--dry-run`).
- **CSV file:** the first row has the names of the columns. You need only the columns that you use, and the command
  refuses an unknown column. For routing rules, use an NDJSON file. The columns are:
  - `target_url`, `slug`, `title`, `description`, `domain`, `deeplink_path`, `template`, `expired_url`, and `ref`;
  - `tags`, with `;` between two tags, and `is_active`, with `true` or `false`;
  - `starts_at` and `expires_at`;
  - `utm_source`, `utm_medium`, `utm_campaign`, `utm_term`, and `utm_content`;
  - `og_title`, `og_description`, `og_image_url`, `og_site_name`, `og_type`, and `og_twitter_card`.
- **CSV file of `kyberware links list --all --output csv`:** you can import it without a change. A new short link then
  has only the domain, the slug, the title, the target URL, and the tags. It has no routing rules, and it is active,
  also if the old one is archived. The import removes the `'` that the CSV output adds
  ([Output Formats and Scripting](#output-formats-and-scripting)). A text of your own that starts with `'` and a formula
  character also loses its `'`.
- **NDJSON file:** one JSON object on each line, with the members of `POST /api/v1/links`
  ([OpenAPI document](../src/Kyberware.Control/openapi/kyberware-control.json)). For a reference of your own, write
  `{"ref": "…", "link": { … }}`. The import refuses an unknown member. It also refuses a name that is not exact, for
  example `Web` in place of `web`.
- **Times in a file:** write each time with `Z` or an offset, for example `2026-12-31T23:59:00Z` or
  `2027-01-01T00:59:00+01:00`. Without them, a time is in UTC in an NDJSON file, and in the time zone of your computer
  in a CSV file.
- **Values for each row:** `--tag` adds a tag to each row. `--domain` and `--template` apply to the rows that name none.

### `domains`

| Command | What it does |
|---|---|
| `kyberware domains list` | Shows the domains of the workspace. |
| `kyberware domains get <domain>` | Shows one domain with its status, its DNS record, and its last checks. |
| `kyberware domains add <host>` | Adds a domain. With `--default`, new short links use it. If the server needs a DNS TXT record, the command shows this record. |
| `kyberware domains edit <domain>` | Changes only the values that you name. `--deactivate` switches the domain off, and asks first. `--activate` switches it on again. |
| `kyberware domains verify <domain>` | Checks that the host has a public address, and then HTTPS and the association files. If the server needs a DNS TXT record, the command checks this record first. If a check fails, the exit code is 5. |
| `kyberware domains history <domain>` | Shows the newest 200 results, which are about 50 checks. `--limit <n>` shows up to 5,000. |
| `kyberware domains remove <domain>` | Removes a domain that has no short links. It asks you to type the host. |

```sh
kyberware domains add go.example.com --default
kyberware domains verify go.example.com --wait --timeout 30m
kyberware domains edit go.example.com --consent-mode aggregate_only
kyberware domains history go.example.com
```

- **DNS TXT record:** a new domain needs it as soon as the server has more than one workspace. Until the server finds
  the record, the domain is off. A domain that is on stays on, and `kyberware domains list` shows
  `active, ownership not verified`. `--wait` looks for the record every 30 seconds, for 10 minutes or for the time in
  `--timeout`.
- **Setting of the server:** `KYBERWARE_REQUIRE_DOMAIN_OWNERSHIP_VERIFICATION` (Helm:
  `control.config.requireDomainOwnershipVerification`) changes this rule. With `true`, each new domain needs the record.
  With `false`, no domain needs it. With an empty value, no domain needs it either if `KYBERWARE_SINGLE_TENANT` is `true`
  and `KYBERWARE_INSTANCE_TENANT_ID` is empty.
- **Check `DNS`:** it fails when the host does not resolve, or when one of its addresses is not public. The output does
  not say which of the two it is. The log of the control plane has the reason: look for `is not a permitted destination`.
- **Association files:** `/.well-known/apple-app-site-association` for iOS, and `/.well-known/assetlinks.json` for
  Android.
- **Consent mode:** a domain can only have a stricter consent mode than its workspace. `inherit` removes it from the
  domain.

**If a different workspace has the host,** `kyberware domains add <host>` ends with exit code 5. You can prove that the
host is yours, with each value of the setting:

1. Run `kyberware domains add <host>` with a key of your own workspace. The output shows a TXT record. With `--json`,
   this record is in the hint on standard error.
2. Publish this record. It belongs to your workspace only: the key of the instance operator gives a different record.
3. Run `kyberware domains add <host>` again.
   - If the output shows the TXT record again, the server did not find it. Try again after one hour. A DNS server can
     remember that the record did not exist.
   - If the output does not show the TXT record anymore, the server found it, but the other domain keeps the host. Its
     workspace proved the ownership, or visitors used the domain and it has a short link in quarantine. Ask the instance
     operator.
4. **Verification:** Run `kyberware domains verify <host>`. Each check must pass.

> **CAUTION — Loss of a Host:** A domain can lose its host to a different workspace, also while the domain is on. This is
> possible only while nobody verified its ownership. To prevent it, publish the TXT record that
> `kyberware domains get <domain>` shows, and run `kyberware domains verify <domain>`. If the setting of the server is
> `false`, only the answer to `POST /api/v1/domains/{id}/verify-ownership` has this record.

- **With its own TXT record,** a workspace can take such a host at any time. The only exception is a domain that
  visitors used, and that has a short link in quarantine.
- **Without a TXT record,** a workspace can take the host 24 hours after its registration (the default of the server).
  This is possible only on a server that needs the record. The domain must be off, and it must have no short links, no
  apps, and no counted click.
- **Counted clicks:** the server counts a click up to about 75 minutes later, and only if its short link still exists.
  With the experimental ClickHouse provider, it counts no click for this rule.
- **After the loss,** the domain is off, and its host ends with `.invalid`. You cannot verify it, and its short links do not
  open. Create them again on a different domain, delete them here, and remove the domain.

### `apps` and `apps sdk-keys`

| Command | What it does |
|---|---|
| `kyberware apps list` | Shows the apps of the workspace. |
| `kyberware apps get <app>` | Shows one app. |
| `kyberware apps add ios <bundle-id> --team-id <id>` | Registers an iOS app with the ID of your Apple team. |
| `kyberware apps add android <package> --fingerprint <sha256>` | Registers an Android app with the fingerprint of its certificate. |
| `kyberware apps edit <app>` | Changes only the values that you name. |
| `kyberware apps remove <app>` | Removes an app with its SDK keys, its installs, and their attributions. It asks you to type the bundle ID. |
| `kyberware apps sdk-keys list <app>` | Shows the SDK keys of an app. |
| `kyberware apps sdk-keys create <app>` | Creates an SDK key. It shows the secret only one time. |
| `kyberware apps sdk-keys revoke <app> <key>` | Revokes an SDK key. It asks you to type the prefix. |

```sh
kyberware apps add ios com.example.shop --team-id ABCDE12345 --store-id 123456789
kyberware apps sdk-keys create ios:com.example.shop
```

- **Fingerprint:** use the SHA-256 fingerprint of the app signing key, and not of the upload key. In Play Console, it is
  in Protected with Play › Play app signing.
- **Domain:** without `--domain`, `apps add` pairs the app with the default domain. For this, a key with scopes also
  needs `domains:read`.
- **Apps of one domain:** a domain can have at most 100 apps. For a further app, `apps add` and `apps edit` end with exit
  code 5 and change nothing.

### `webhooks` and `webhooks deliveries`

A webhook sends the events of your workspace to your own HTTPS endpoint.

| Command | What it does |
|---|---|
| `kyberware webhooks list` | Shows the webhooks. `--all` also shows the removed ones. |
| `kyberware webhooks add <url> --event <event>` | Adds a webhook for one or more events. It shows the signing secret only one time. |
| `kyberware webhooks test <webhook>` | Sends a signed test event now, and shows the answer of the endpoint. If the endpoint does not accept it, the exit code is 5. |
| `kyberware webhooks remove <webhook>` | Switches a webhook off. You cannot switch it on again. It asks you to type the host. |
| `kyberware webhooks deliveries list` | Shows the newest 100 deliveries. `--limit <n>` reads up to 10,000. `--status <status>` and `--webhook <webhook>` select from these deliveries. `--payload` shows their bodies, and `--all` also shows the deliveries of removed webhooks. |
| `kyberware webhooks deliveries replay <delivery>` | Sends a failed delivery again. A short ID finds only the newest 1,000 deliveries. |
| `kyberware webhooks deliveries replay-dead` | Sends the deliveries with the status `given-up` again, at most 10,000. `--limit <n>` sets a smaller number. |

```sh
kyberware webhooks add https://hooks.example.com/kyberware --event attribution.created
kyberware webhooks test hooks.example.com
kyberware webhooks deliveries list --status failed
kyberware webhooks deliveries replay-dead --limit 100
```

- **Address:** its host must have a DNS record with a public address. The server refuses each other address (exit
  code 5).
- **Events:** `attribution.created`, `link.created`, `link.updated`, `link.quarantined`, `link.released`,
  `domain.verification_failed`, and `webhook.test`. Only `kyberware webhooks test <webhook>` sends `webhook.test`.
- **`link.created` and `link.updated`:** they have `link_id`, `domain_id`, `slug`, and `version`. The server sends them
  when you create, import, change, or archive a short link. The deletion of a short link sends no event.
- **Status of a delivery:** `waiting`, `retrying`, `given-up`, or `delivered`. The value `failed` selects `retrying` and
  `given-up`.
- **Signature:** `v2` signs the time, the ID of the webhook, and the body. `webhooks add` shows this ID and names the key
  that signs now. Store the ID, because your endpoint must not take it from a request. For a webhook that you already have,
  `kyberware webhooks list --json` shows the complete ID, and the table shows only its last 8 characters. The server replaces the
  key regularly. Thus your endpoint must find the key by the `kid` of each delivery
  ([Webhook Signing Keys](../README.md#webhook-signing-keys)).

### `stats`

| Command | What it does |
|---|---|
| `kyberware stats summary` | Shows the totals of a period with their curve, and compares them with the period before. |
| `kyberware stats breakdown <dimension>` | Shows the 10 highest values of a dimension. `--limit <n>` shows up to 5,000. |
| `kyberware stats funnel` | Shows how many clicks became installs, attributed installs, and conversions. |
| `kyberware stats quality` | Shows how many installs have a certain match, an estimated match, or no match. |
| `kyberware stats export` | Saves a report as a CSV or Parquet file. |

```sh
kyberware stats summary --last 7d
kyberware stats summary --from 2026-11-01 --to 2026-11-30 --platform ios
kyberware stats breakdown country --last 30d --limit 20
kyberware stats breakdown link --template "Winter sale"
kyberware stats funnel --link autumn
kyberware stats quality --last 90d
kyberware stats export --report breakdown --dimension channel -o channels.csv
kyberware stats export --format parquet -o clicks.parquet
```

- **Period:** `--last`, or `--from` and `--to`. A date includes the complete day. The default is the last 30 days, and
  the maximum is 731 days.
- **Older data:** if the period starts more than 30 days ago, the command counts whole days in UTC. Some numbers can
  then be too low, and a warning names them. An export of such a period ends at 00:00 UTC of the current day at the
  latest.
- **Late events:** after an offline period, a device can send its events more than about three hours late. A conversion or
  a match from them can then be missing in a period of whole hours or whole days. If the period starts in the last 30 days,
  you can count the single events: end it some seconds earlier, for example with `--to 2026-11-30T23:59:50Z`.
- **Dimensions:** `country`, `region`, `platform`, `os-family`, `device-class`, `channel`, `language`, `referrer-host`,
  `decision`, `link`, `template`, and `ab-bucket`.
- **`--link` and `--template`:** all numbers are only for these short links. Installs count only if the server
  attributed them to these short links, and conversions only if they came after the click.
- **`--country`:** in a breakdown, it applies to all numbers. In the other reports, it applies only to the clicks, and
  `stats quality` refuses it.
- **`--platform`:** it applies to all numbers. In a breakdown, the browser of the click decides for all of them. In the
  other numbers, the browser decides for the clicks, and the app decides for the installs and conversions. The channels
  of `stats summary` are a breakdown too.
- **Conversion values:** `stats breakdown` shows one amount for each currency. The values belong to the click of an
  attributed install, so they need the consent mode `full`. The server gives at most 200 amounts for one row. A warning
  tells you when amounts are missing. JSON, YAML, and CSV then have `values_truncated` with the value `true` for this row.
- **Exports at the same time:** the server makes one export of a workspace at a time. If another one runs, `stats export`
  waits up to 30 seconds and tries again two times.
- **The download broke off:** the server ends a statistics export after 15 minutes. It also ends one over a connection that
  is slower than 64 KiB per second. Use a faster connection or a smaller `--limit`, and run the command again.

### `watch`

`kyberware watch` shows the clicks, installs, webhook deliveries, and abuse reports live.

```sh
kyberware watch
kyberware watch --last 1h --interval 10s
kyberware watch --json --stop-after 5m
```

- **Keys:** `q` or Esc ends the command, and `p` stops and starts the display. Ctrl+C ends it with exit code 130.
- **Without a terminal:** use `--json` (one JSON object on each line), `--output yaml`, or `--output csv`.
- **Period:** `--last` is the period that the numbers count, from 1 minute (the default) to 24 hours. `--interval` is
  the time between two counts, from 2 to 60 seconds (default 5).
- **End:** `--stop-after` ends the command after a time, from 10 seconds to 30 days. The exit code is then 0.

### `abuse`

| Command | What it does |
|---|---|
| `kyberware abuse reports` | Shows the open abuse reports against the short links of your workspace. |
| `kyberware abuse queue` | Shows the open abuse reports of all workspaces. |
| `kyberware abuse decide <report> --decision <decision> --note <text>` | Records a decision: `triaged`, `confirmed`, `rejected`, or `resolved`. The workspace of the short link can read the note. The short link does not change. |
| `kyberware abuse quarantine <link-id> --reason <text>` | Withdraws a short link of any workspace. It then answers HTTP `410`. The command asks first. |
| `kyberware abuse release <link-id> --reason <text>` | Ends the quarantine of a short link. It asks first. |

Only the [instance operator](#instance-operator) can use the last four commands.

```sh
kyberware abuse reports --all
kyberware abuse queue
kyberware abuse decide 9c41d7e2 --decision rejected --note "The target is the company's own shop."
```

The first two commands read the oldest 200 reports of each open status: `new`, `triaged`, and `confirmed`. `--all` also
reads the reports with the status `rejected` or `resolved`. `--limit <n>` reads up to 10,000 of each status.

> **WARNING — Dangerous Link Stays Active:** If Valkey does not answer, `abuse quarantine` succeeds, but the short link
> can stay active for up to 10 minutes. After the command, look for the event ID 5902 in the log of the control plane.
> If you find it with this short link, run the command again when Valkey works.

```sh
kyberware abuse quarantine 7319422148110589953 --reason "Phishing page reported by the bank."
```

The same is true for `abuse release`: without Valkey, the short link can stay in quarantine for up to 10 minutes.

### `keys`

| Command | What it does |
|---|---|
| `kyberware keys list` | Shows the API keys. `--all` also shows the revoked ones. |
| `kyberware keys create --name <name> --role <role>` | Creates an API key with the role `owner`, `admin`, `editor`, or `viewer`. It shows the secret only one time. |
| `kyberware keys revoke <key>` | Revokes an API key. It asks you to type the name. |

```sh
kyberware keys list --all
kyberware keys create --name laptop --role admin --expires-in 90d
```

- **Role:** a new key cannot have a stronger role than the key that creates it.
- **Scopes:** `--scope` limits a key to some [scopes](#roles-and-scopes). A key with scopes can create only keys with
  its own scopes.
- **End:** `--expires-in` or `--expires-at` limits the lifetime of a key.
- **Last owner key:** the server does not revoke the last owner key that can manage API keys, if you use an API key
  (exit code 5). With single sign-on, you must type its name in a terminal. `--yes` does not answer this question.

> **WARNING — Loss of Access:** Without single sign-on, no command gives you access again after you lose the last owner
> key. Keep two owner keys without scopes, and keep one of them away from your daily work.

### `workspace` and `workspaces`

| Command | What it does |
|---|---|
| `kyberware workspace show` | Shows your workspace with its name, slug, status, and consent mode. |
| `kyberware workspace edit` | Changes the name (`--name`) or the consent mode (`--consent-mode`) of your workspace. |
| `kyberware workspaces list` | Shows the workspaces of the server. `--all` also shows the deleted ones. |
| `kyberware workspaces create <slug>` | Creates a workspace. Nobody can change the slug later, or use it again. |
| `kyberware workspaces edit <workspace>` | Changes the name or the consent mode. `--suspend` stops the keys, the sign-ins, and the short links of a workspace, and asks first. `--activate` starts them again. |
| `kyberware workspaces delete <workspace>` | Deletes a workspace permanently. Its short links stop, and its data stays for the audit log. It asks you to type the slug. |

Only the [instance operator](#instance-operator) can use the commands of `workspaces`.

```sh
kyberware workspace edit --name "Acme Group"
kyberware workspace edit --consent-mode full
kyberware workspaces create acme --name "Acme Inc." --consent-mode aggregate_only
kyberware workspaces edit acme --suspend
```

- **New workspace:** it has no API key, and you cannot create one from a different workspace. Its people use single
  sign-on. From the second workspace on, each new domain needs a [DNS TXT record](#domains).
- **Workspace of the instance operator:** nobody can suspend or delete it.
- **Consent mode:** [Consent Modes](../README.md#consent-modes) says what the server stores in each one. Deferred deep
  links need `full`. With `off`, `stats` counts no installs and no conversions.

**Consent mode for other organizations:** each owner of a workspace can make its consent mode wider, and no setting of
the server prevents this. If this decision must stay with you, sign in to each workspace of a different organization as
an owner, and do these steps:

> **WARNING — Loss of Access:** Do not do these steps in the workspace of the instance operator. The commands of the
> [instance operator](#instance-operator) need the scope `tenants:write`. After step 4, no API key has this scope, and
> without single sign-on no command gives it back.

1. Create two owner keys with each scope except `tenants:write`. Do not omit a different scope, because a key can create
   only keys with its own scopes:

   ```sh
   kyberware keys create --name <name> --role owner --scope links:read,links:write,domains:read,domains:write,apps:read,apps:write,tenants:read,keys:read,keys:write,analytics:read
   ```
2. Save the secrets of the two keys in safe storage. The command shows each secret only one time.
3. Sign in with one of these keys: `kyberware login`.

   > **WARNING — Loss of Access:** A revoked key does not work anymore. Do step 4 only if `kyberware whoami` shows one
   > of the new keys and you saved both secrets.
4. Revoke each other owner key.
5. Give the people of the workspace the role `admin` at the identity provider.
6. **Verification:** Run `kyberware keys list`. Each owner key must have scopes, but not the scope `tenants:write`.

These two keys replace the two owner keys without scopes from [`keys`](#keys). Use them only for the work that needs an
owner, for example API keys, webhooks, and the export.

### `privacy`

`kyberware privacy erase <install-id>` erases the data of one install, for example after the request of a person. It
asks you to type the installation ID. This command is only one step of the procedure
[Erase the Data of an App Installation](../README.md#erase-the-data-of-an-app-installation). Do its other steps too.

> **WARNING — Irreversible Data Loss:** You cannot recover the erased data. Compare the installation ID with the request
> before you run the command.

```sh
kyberware privacy erase 3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13
```

- **The command erases** the install, its attributions, and its SDK events in PostgreSQL. In the stored webhook
  deliveries, it replaces the `install_id` with `[erased]`.
- **The command does not erase** the `click_id` of a stored delivery, the deliveries that your endpoint received, your
  earlier exports, and a copy in ClickHouse.
- **Claim codes, login hints, and click events** have no `install_id`, so the command leaves them. The server deletes
  them at the end of their [lifetime](../README.md#lifetime-of-the-data).
- **Refused IDs:** the command refuses an ID with white space, a control character, or `/`, and the IDs `.` and `..`.
  The database can have such an ID from before `1.0.0-b1`
  ([Erase an Old Installation ID](../README.md#erase-an-old-installation-id)).

For a copy of the data, first use [`export`](#export).

### `export`

`kyberware export` saves the data of your workspace as one ZIP file.

```sh
kyberware export -o kyberware-export.zip
```

- **The file has** the workspace, domains, apps, templates (as campaigns), short links, webhooks, API keys, installs,
  attributions, abuse reports, and the audit log.
- **The file does not have** click events, SDK events, login hints, claim codes, webhook deliveries, domain checks, or
  secrets. It also does not have old versions of short links, short links in quarantine, revoked API keys, or SDK keys.
  `kyberware stats export` saves the statistics.
- **Audit log in the file:** for a quarantine, its end, and a decision about an abuse report, it does not identify the key
  or the person of the instance operator.
- **`-o`** names a file or a directory. In a directory, the file gets the name that the server gives.
- **Exports at the same time:** the server makes one file of a workspace at a time. If another one runs, the command waits
  up to 30 seconds and tries again two times.
- **The download broke off:** the server ends an export after 30 minutes. It also ends one over a connection that is slower
  than 64 KiB per second. Use a faster connection, and run the command again.
- **Protection:** the file has installation IDs. Keep it in safe storage, and delete it when you do not need it anymore.

### `completion`

`kyberware completion <shell>` prints the script that completes the commands in your shell
([Shell Completion](#shell-completion)).

## Output Formats and Scripting

`--output <table|json|yaml|csv>` selects the format of a command. In a script, use `--json` and the
[exit codes](#exit-codes). `kyberware watch --json` writes NDJSON: one JSON object on each line.

- **Streams:** the data goes to standard output, and warnings and errors go to standard error. With `json`, `yaml`, and
  `csv`, all other messages also go to standard error. Thus standard output has only the data.
- **Colors:** they are off with `--no-color`, `NO_COLOR`, or `TERM=dumb`, and when the output does not go to a terminal.
  Without a terminal, a long line also stays in one piece.
- **Times:** a table uses your time zone. CSV uses UTC, and JSON and YAML use the times of the API.
- **Numbers:** a table shows them for persons and not for programs, for example `1,204`, `12.4%`, or `12.4 MB`.
- **Questions:** if you cannot undo an action, the command asks you to type the slug, the host, or a different name of
  the object. For some other changes, it asks for yes or no. If you decline, nothing changes, and the exit code is 0 (5
  in `links rules edit`).
- **Questions in a script:** `--yes` answers both kinds of questions. Without a terminal and without `--yes`, a question
  ends the command with exit code 2. The only exception is the [last owner key](#keys).
- **Secrets:** `keys create`, `apps sdk-keys create`, `webhooks add`, and `setup` show a new secret only one time. Save
  it immediately.
- **Files:** in `links qr`, `stats export`, and `export`, `-o <file>` names the file, and `--force` replaces it. `-o -`
  writes to standard output, but no command writes a PNG, Parquet, or ZIP file to a terminal. On Linux and macOS, only
  you can read the file.
- **PowerShell:** use `-o <file>` and not `>`, because pipes and `>` can change the content.
- **Rate limit:** if a long list comes to the rate limit of the server, the command waits for up to one minute, and then
  continues. Before the first page of a list, it waits for at most 30 seconds. If the server asks for more, the command
  ends with exit code 1. The message shows when you can try again.

Example for bash:

```sh
kyberware links list --tag q4 --json | jq -r '.[].short_url'
kyberware privacy erase "$install_id" --yes --json > erase.json || echo "erase failed: exit $?" >&2
```

Example for PowerShell. Windows PowerShell 5.1 needs the parentheses to read each object of the list:

```powershell
(kyberware links list --tag q4 --json | ConvertFrom-Json) | Select-Object slug, short_url
kyberware privacy erase $installId --yes --json
if (!$?) { throw "kyberware failed with exit code $LASTEXITCODE" }
```

### CSV Output

- **Format:** RFC 4180, with a header row, CRLF at the end of each line, and no byte order mark.
- **Formula characters:** a spreadsheet program can run a text as a formula. This is possible if the text starts with
  `=`, `+`, `-`, `@`, a tab, or a carriage return. Thus the CLI client writes `'` before such a text. It also does this
  after a `;` or a line break, and if spaces or one `"` come before the character.
- **Exact values:** use `--json`. In CSV, the CLI client never adds `'` to a number or to a new secret.
- **Excel:** open the file with Data › From Text/CSV. If your region uses `;` between the values of a list, as in
  Slovak, Czech, or German, a double-click divides the file at each `;`.
- **Terminal:** the CLI client shows U+FFFD in place of a control character.

## Exit Codes

| Code | Meaning |
|---|---|
| 0 | The command did its work. Also: you declined a question (not in `login`), or `status` made its report. |
| 1 | The server, the network, or the credential store failed. Also: the rate limit, an interrupted download, or a pipe that closes during `watch` or `-o -`. Also: a standard output that the command cannot write, for example on a full disk. A change that the command made before stays. Also: a server that is too old, that does not have the operation, or that gives an answer that the CLI client cannot read. |
| 2 | The command line is not correct. Also: a question without a terminal and without `--yes`, or a file that exists without `--force`. Also: a binary file for a terminal, or a server that does not belong to the profile. Also: a sign-in that needs `--audience`, because there is no terminal for the answer. |
| 3 | The object does not exist. |
| 4 | You are not signed in, or your credential does not permit the action. Also: the identity provider gave a token without the audience of the server. |
| 5 | The data is not valid, there is a conflict, or a check failed (for example in `domains verify`). Also: a CLI client that is too old for the server. |
| 130 | You stopped the command with Ctrl+C. Also: you declined the question about the audience in `login`. Also: the editor of `links rules edit` ended with an error. |

## Shell Completion

With the completion script, the Tab key completes commands, options, fixed values, names of profiles, and server
addresses. It does not complete slugs, hosts, or IDs, because it never asks the server.

**Prerequisites:** `kyberware` is in your `PATH`. Your shell is PowerShell 7, Windows PowerShell 5.1, bash 3.2, zsh 5.0,
or fish 3.0, or a later version. `cmd.exe` has no completion.

1. Load the script in this terminal. In PowerShell:

   ```powershell
   kyberware completion powershell | Out-String | Invoke-Expression
   ```

   In bash:

   ```sh
   eval "$(kyberware completion bash)"
   ```

   In zsh:

   ```sh
   source <(kyberware completion zsh)
   ```

   In fish:

   ```sh
   kyberware completion fish | source
   ```
2. Type `kyberware`, a space, and `li`, and press Tab. The shell must complete the word `links`.
3. Load the script in each new terminal. The steps for your shell are below.
4. **Verification:** Open a new terminal, and do step 2 again.

**PowerShell:** add the command of step 1 to your profile. This is the file that `$PROFILE` names, and PowerShell 7 and
Windows PowerShell 5.1 have different ones. If the file does not exist, create it first:

```powershell
if (-not (Test-Path $PROFILE)) { New-Item -ItemType File -Path $PROFILE -Force }
```

- PowerShell reads a profile only if the execution policy permits local scripts. `Get-ExecutionPolicy` shows the policy.
- For a faster start, save the script one time with
  `kyberware completion powershell > "$HOME/.kyberware-completion.ps1"`. Then add `. "$HOME/.kyberware-completion.ps1"`
  to your profile.

**bash:** add the command of step 1 to `~/.bashrc`, or to `~/.bash_profile` on macOS. If you have bash-completion 2, you
can save the script in place of this:

```sh
mkdir -p ~/.local/share/bash-completion/completions
kyberware completion bash > ~/.local/share/bash-completion/completions/kyberware
```

**zsh:** add the command of step 1 to `~/.zshrc`, after `compinit`. Oh My Zsh and Prezto start `compinit` themselves.
Without them, first add `autoload -Uz compinit && compinit`. As an alternative, save the script:

```sh
mkdir -p ~/.zfunc
kyberware completion zsh > ~/.zfunc/_kyberware
```

Then add `fpath=(~/.zfunc $fpath)` to `~/.zshrc`, before `compinit`. If Tab completes nothing, run
`rm -f ~/.zcompdump; compinit` one time.

**fish:** save the script:

```sh
kyberware completion fish > ~/.config/fish/completions/kyberware.fish
```

Save each script from its own shell. In Windows PowerShell 5.1, `>` writes UTF-16, and bash, zsh, and fish cannot read
it. WSL is Linux, so install the program for Linux there.

## Troubleshooting

| Symptom | Cause | Remedy |
|---|---|---|
| `Cannot reach the Kyberware server at …` | The address, the network, or the proxy is not correct. | Check `--server`, `HTTPS_PROXY`, and `NO_PROXY`. Run the command again with `--verbose`. |
| `Cannot reach the Kyberware server at …: the secure (TLS) connection could not be established.` | An internal authority issued the certificate, for example Caddy with `KYBERWARE_TLS=internal`. | Add this authority to the trust store of your operating system. On Linux, you can also set `SSL_CERT_FILE`. |
| The message says that the server redirected the request. | The CLI client does not follow a redirect. | Use the address in the message, usually with `https://`. |
| `This CLI client is too old for this server.`, `This server is too old for this CLI client.`, or `The server does not have this operation.` A message can also say that this version of the CLI cannot read an answer, or does not know it. | The server and the CLI client have different releases. | [Install the CLI client of the same release](#upgrade). |
| `This server is too old for this CLI client.`, but the releases are the same. | A proxy removes the header `Kyberware-Api-Version` from the answers of the control plane. | Configure the proxy to keep this header. With `--verbose`, the CLI client shows if the header is missing. |
| A command ends with exit code 4, although you signed in. | This session does not reach the keyring, or your role is not sufficient. | Read the message. See [Credential Stores](#credential-stores) and [Roles and Scopes](#roles-and-scopes). |
| Single sign-on fails. | The redirect address, its port, the audience, or a claim is not correct. | Compare the settings with [What the Identity Provider Needs](#what-the-identity-provider-needs). In an SSH session, use `--no-browser` or `--device`. |
| `kyberware links rules edit <link>` shows `The editor returned at once.` | The editor opens the file in a window that is already open, for example Notepad of Windows 11. | Close this window, or set `KYBERWARE_EDITOR` to an editor that waits, for example `code --wait`. |
| In Git Bash on Windows, `--deeplink-path /promo/autumn` fails with `The deep link path must not contain control characters or whitespace.` | Git Bash changes a value that starts with `/`. | Write `MSYS_NO_PATHCONV=1` before the command. |
| Windows PowerShell 5.1 shows `Required argument missing for option:`. | This shell does not pass the empty value `""`. | Write `'""'` in place of `""`. |
| Windows PowerShell 5.1 shows one empty row, or a file is damaged. | `ConvertFrom-Json` gives the list as one object. `>` changes the content of a file. | Use the parentheses of the [example](#output-formats-and-scripting), and `-o <file>` in place of `>`. |
| Windows shows boxes or question marks in place of `✓` and `✗`, or simple charts. | The font of the old console window does not have these characters. | Use Windows Terminal. Each sign also has a text, so you lose no information. |
| macOS or Windows blocks the program. | The program has no signature of Apple or Microsoft. | See [If Your System Blocks the Program](#if-your-system-blocks-the-program). |

> **WARNING — Loss of Access:** `kyberware logout --all` deletes each stored API key, and it does not ask first. No
> command shows a key again. Make sure that you have a copy of each key.

**To start again,** run `kyberware logout --all`. Then delete the [configuration directory](#configuration-directory),
and sign in.
