# The login command

The NuGet package `TradeSmart.Tool` is a .NET tool, command `tradesmart`, that logs you in once a day
and saves the day's access token, so that `TradeSmart.FromEnv()` finds it. It writes the same files
as the login command of every other TradeSmart SDK (Python `python -m tradesmart login`, JavaScript
`npx tradesmart login`, Java `java -jar tradesmart-<version>.jar login`, Go and Rust `tradesmart login`): the same folder, names and format, so one
login serves every SDK.

Run it without installing anything (`dnx` comes with the .NET 10 SDK and later; the tool runs on
.NET 10 or any newer runtime, so a machine with only .NET 11 runs it too):

```bash
dnx TradeSmart.Tool login        # the default command: no command does the same
dnx TradeSmart.Tool token-path   # print the token file's path
dnx TradeSmart.Tool logout       # delete the saved login
dnx TradeSmart.Tool --help       # every option
```

Or install it once and call it `tradesmart`:

```bash
dotnet tool install --global TradeSmart.Tool
tradesmart login
```

The tool's messages name it `dnx TradeSmart.Tool`, which works either way. The tool's assembly is
`TradeSmart.Tool.dll`; the library package `TradeSmart` is all your program needs.

You need your Client ID, the App Key and the Secret Key of your API app, and
`http://127.0.0.1:8080/callback` registered as the Redirect URL
([Get API access](getting-started.md#1-get-api-access)).

## The sandbox

`--sandbox` (on `login`, `token-path` and `logout`; or `TRADESMART_ENVIRONMENT=sandbox`) works against
TradeSmart's sandbox instead of your live account: its login page, `sandbox-token.json`,
`sandbox-credentials.json` and only the `TRADESMART_SANDBOX_*` variables. It never saves over or removes
a production login, and the other way round. The command's first line says `SANDBOX: ...`, and a first
login with no saved keys shows how to ask TradeSmart for sandbox access instead of the account-opening
line. `--sandbox` together with `TRADESMART_ENVIRONMENT=production` is a usage error (exit code `2`).
See [The sandbox](sandbox.md).

## What `login` does

1. Asks for what it does not have (Client ID, App Key, Secret Key; the Secret Key is typed without
   echo). On a first login, when it has to ask for the Client ID (no `--client-id`, no
   `TRADESMART_CLIENT_ID`) and there is no saved login and no saved keys, it first shows where to open
   an account. It never does with `--client-id` or `TRADESMART_CLIENT_ID` set, so not with the Docker
   `login` command below either (it passes `--client-id`).
2. Opens the TradeSmart login page in your browser and waits up to 120 seconds on `127.0.0.1:8080`
   for the redirect to `/callback`. The first valid code wins and is exchanged once; a later
   redirect gets HTTP 409 "Login already received". The server keeps at most 32 connections open: a
   new one beyond that closes the oldest that has not sent its request yet, or is refused when all
   have. Each connection gets 10 seconds for the request and the reply (up to about 12 seconds
   before it is closed), so idle connections from another local program cannot keep the redirect
   out.
3. If no browser can be opened, the port is busy, the wait runs out or you pass `--no-browser`, it
   prints the URL and asks you to paste the code or the whole redirect URL. This is a fallback: on a
   machine with a browser the login completes by itself.
4. Checks that the token belongs to the Client ID you asked for (TradeSmart has no OAuth `state`),
   and saves nothing if it does not.
5. Saves the login and prints the name, the Client ID and the expiry (IST). The token is valid until
   the next 06:00 IST.

It never prints or logs the token, the Secret Key, the checksum or the code; an unexpected error
shows only its type. Exit codes: `0` success, `1` the login failed or was cancelled, `2` a usage or
configuration error.

**Ctrl-C** cancels the command ("Cancelled.", exit code `1`). If you press it while the token or the
keys are being written, the command waits for the save to finish first, so no temporary file holding
a secret is left behind. When the input is redirected (not a terminal), the command warns once that
what you type is not hidden and reads plain lines.

## Options

| Option | Applies to | What it does |
| --- | --- | --- |
| `--token-file PATH` | all | Use this token file instead of `TRADESMART_TOKEN_FILE` (`TRADESMART_SANDBOX_TOKEN_FILE` with `--sandbox`) or the per-user default |
| `--sandbox` | all | Use the TradeSmart sandbox, not your live account: its login page, token file, saved keys and variables |
| `--client-id ID` | login | Your Client ID (else `TRADESMART_CLIENT_ID`, with `--sandbox` `TRADESMART_SANDBOX_CLIENT_ID`, else a prompt) |
| `--client-id ID` | logout | Only with `--forget-keys` (else a usage error): forget only this Client ID's keys. No environment variable or prompt is read |
| `--app-key KEY` | login | Your App Key. Prefer `TRADESMART_APP_KEY` (`TRADESMART_SANDBOX_APP_KEY` with `--sandbox`) or the prompt: command-line arguments are visible to other local users |
| `--port PORT` | login | The port of the redirect URL (1 to 65535, default 8080); it must match the registered Redirect URL |
| `--listen-host IP` | login | The IPv4 address the callback server binds (default `127.0.0.1`); see Docker below |
| `--no-browser` | login | Do not open a browser or listen: print the URL and ask for the code |
| `--no-save-keys` | login | Do not save the keys typed at the prompt (or given with `--app-key`) |
| `--forget-keys` | logout | Also remove the saved keys: of `--client-id` only, or of every Client ID without it |

Options take `--option VALUE` or `--option=VALUE`. The Secret Key comes only from
`TRADESMART_SECRET_KEY` (`TRADESMART_SANDBOX_SECRET_KEY` with `--sandbox`), the saved keys or the no-echo prompt, never from an option. `--listen-host`
accepts IPv4 addresses only: an IPv6 address or a host name is a usage error (exit code `2`). Whatever
address the callback server binds, the Redirect URL the command uses stays
`http://127.0.0.1:<port>/callback`; an address other than a loopback one prints a warning.

## The saved login

The token goes to `TRADESMART_TOKEN_FILE`, else `%APPDATA%\tradesmart\token.json` on Windows, else
`$XDG_CONFIG_HOME/tradesmart/token.json` (fallback `~/.config/tradesmart/token.json`); `token-path`
prints it. It is created readable only by you and replaced atomically: a `0700` folder and a `0600`
file on Linux and macOS; on Windows an access list with full control for you only (and for the
Administrators group too when an elevated process writes it, as that group then owns new files) and
nothing inherited from the folder, so it stays private even outside your profile
([Deviations](deviations.md)). On Linux and macOS an existing `tradesmart` folder of the default
location that group or others can access is restricted to you when the command saves (it prints one
line); any other folder is left as it is, with a warning when group or others can write to it
([Deviations](deviations.md#the-saved-login)). When you log in to another file with `--token-file`, the command
prints how to set `TRADESMART_TOKEN_FILE` (for a POSIX shell, PowerShell and cmd) so that
`FromEnv()` reads it:

```csharp
using var fromSavedLogin = TradeSmart.FromEnv(); // the saved login, or TRADESMART_CLIENT_ID and TRADESMART_ACCESS_TOKEN
Console.WriteLine(fromSavedLogin.ClientId);
```

When it finds no saved login, `FromEnv()` throws a `ConfigurationException`, and for an expired one an
`AuthenticationException`; both messages say to run `dnx TradeSmart.Tool login` (or another SDK's
login command). A token file (or `credentials.json`) that is empty, not a regular file (a pipe or a
device) or over 64 KiB is refused without being read
([Deviations](deviations.md#the-saved-login)).

## Saved keys

So that the next login asks only for the browser step, the command saves your App Key and Secret
Key per Client ID.

- **Where:** `credentials.json` beside the token file in use (on Windows `%APPDATA%\tradesmart\`,
  else `~/.config/tradesmart/`, or beside `--token-file`).
- **What is saved:** only keys you typed at the prompt or gave with `--app-key`, and only after the
  token was saved; keys from environment variables are never saved. A failed save only warns.
- **Protection:** created readable only by you (mode `0600` in a `0700` folder on Linux and macOS;
  on Windows the same owner-only access list as the token file), replaced atomically. **It is not
  encrypted**: whoever can read the file can read the keys. On Linux and macOS the command refuses a
  keys file open to group or others (its owner is not compared:
  [Deviations](deviations.md#the-saved-login)). On a shared or retired computer remove the keys with
  `dnx TradeSmart.Tool logout --forget-keys`.
- **Keys changed on the dashboard?** A login with outdated saved keys fails; the command says the
  saved keys were used and shows the command that forgets them. Run it and log in again.
- **A damaged or unknown `credentials.json`** stops the login (exit code `2`) before any request,
  with a message naming the file, never its content, and the file is never overwritten. Entries another
  TradeSmart SDK wrote are read the same way and kept unchanged when the command saves
  keys. A `credentials.json` that is a link to another environment's keys file
  (`*-credentials.json`) is refused. A `credentials.json` that is a link to another `credentials.json`
  is read through the link, but the next save replaces the link with a regular file (the linked file
  is not updated), as in the other SDKs.

| Command | Removes |
| --- | --- |
| `dnx TradeSmart.Tool logout` | the saved login only; the saved keys stay |
| `dnx TradeSmart.Tool logout --forget-keys --client-id ID` | the saved login and that Client ID's saved keys |
| `dnx TradeSmart.Tool logout --forget-keys` | the saved login and the saved keys of every Client ID |

## Docker

From a clone of the repository's `sdk-dotnet` folder, build the tool once and run the `login`
service, which publishes the callback port to your computer's loopback only:

```bash
docker compose run --rm deps                                                  # once: fills the NuGet cache
docker compose run --rm dev dotnet build src/TradeSmart.Tool -c Release --no-restore
docker compose run --rm --service-ports login --client-id YOUR_CLIENT_ID
```

Inside the container the callback server listens on `0.0.0.0` (`--listen-host`) so the published
port reaches it; the Redirect URL stays `http://127.0.0.1:8080/callback`. The service keeps the login
(and the saved keys) in the `tradesmart-login` volume, shared with the compose projects of the other TradeSmart
SDKs. The container has no browser: open the URL it prints on your computer.

For the [sandbox](sandbox.md), add `--sandbox` (with your sandbox user id):

```bash
docker compose run --rm --service-ports login --sandbox --client-id YOUR_SANDBOX_USER_ID
```

The container sees only the variables the compose file passes to it; the `login` service passes
`TRADESMART_ENVIRONMENT` and the sandbox variables (`TRADESMART_SANDBOX_CLIENT_ID`,
`TRADESMART_SANDBOX_APP_KEY`, `TRADESMART_SANDBOX_SECRET_KEY`, `TRADESMART_SANDBOX_ACCESS_TOKEN`) when
they are set on your machine, so a `TRADESMART_ENVIRONMENT=sandbox` there selects the sandbox in the
`login` service too. A token-file variable names a path inside the container, so leave
`TRADESMART_TOKEN_FILE` and `TRADESMART_SANDBOX_TOKEN_FILE` unset for the Docker login (the volume holds
both default files). The command asks for the sandbox App Key and Secret Key; its first line says
`SANDBOX:` when it runs in the sandbox.

Only the `login` service passes `TRADESMART_ENVIRONMENT` and the sandbox variables. In the other
services (`dev`, `live`, ...), select the sandbox in the config (`ClientConfig.Environment`), pass
`--sandbox` to `logout` and `token-path`, or add `-e TRADESMART_ENVIRONMENT` (and the sandbox variables,
such as `-e TRADESMART_SANDBOX_CLIENT_ID`) to `docker compose run`.

## Known limits

The command's flows are tested end to end in the SDK's suite with a scripted console, a real
loopback callback server and a scripted browser. Three things need a person at a real terminal; they
are on the release checklist ([CONTRIBUTING.md](https://github.com/trade-smart/TradeSmart-DotNet-SDK/blob/main/sdk-dotnet/CONTRIBUTING.md#gates-before-a-change-is-done),
"Before a release"), checked by hand on Windows and Linux before each release:

- **Ctrl-C at the no-echo Secret Key prompt**: the command prints "Cancelled." and exits `1`, and the
  terminal behaves normally afterwards.
- **Ctrl-C while it waits for the redirect**: "Cancelled.", exit `1`, nothing sent or saved.
- **A real browser launch**: on Windows through the shell, on macOS with `open`, elsewhere with
  `xdg-open` (only `http` and `https` URLs are opened; a launcher that fails within 3 seconds counts
  as no browser, and the command falls back to the paste prompt).

## From code

To log in from your own program, for example a web application, use `LoginUrl()` and
`GenerateSession()` ([Getting started](getting-started.md#your-own-login-flow)).
