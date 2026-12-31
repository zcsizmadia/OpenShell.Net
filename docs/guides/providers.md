<!--
SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
SPDX-License-Identifier: Apache-2.0
-->

# Providers and profiles

A provider holds the credentials and configuration for an external service (a source-control host, an inference API, a data source). Attached to a sandbox, it makes those credentials available to the workload under the gateway's control. A provider profile describes a provider type: its credentials, how they are injected, the endpoints and binaries they are for, and how they are refreshed.

| Client | Area |
| --- | --- |
| `client.Providers` (<xref:OpenShell.IProviderClient>) | Create, get, list, update, delete, and ensure providers; export runtime credentials. |
| `client.SandboxProviders` (<xref:OpenShell.ISandboxProviderClient>) | Attach and detach providers, and wait until a sandbox has installed them. |
| `client.Providers.Profiles` (<xref:OpenShell.IProviderProfileClient>) | List, get, import, update, lint, and delete profiles. |
| `client.Providers.Refresh` (<xref:OpenShell.IProviderRefreshClient>) | Gateway-owned credential refresh: status, configure, rotate, delete, inline secrets. |
| `client.Secrets` (<xref:OpenShell.ISecretClient>) | Workspace secrets shared as refresh material: create, get, list, update, delete, reveal, and edit allowed endpoints. |

## Create and list providers

[!code-csharp[](../snippets/Providers.cs#CreateProvider)]

`EnsureAsync` creates the provider or updates it in place; `CreateAsync` fails with `AlreadyExists` when it exists. <xref:OpenShell.Provider>, <xref:OpenShell.ProviderCredentialValue>, and <xref:OpenShell.RefreshConfig> override `ToString` so secret values never print.

## Attach to a sandbox

Attaching returns a <xref:OpenShell.ProviderMutationReceipt> that names the exact authority the sandbox should install. `WaitAsync` waits, within a timeout of at most one hour, until the sandbox supervisor reports it:

[!code-csharp[](../snippets/Providers.cs#Attach)]

| <xref:OpenShell.ProviderWaitOutcome> | Meaning |
| --- | --- |
| `Complete` | The authority was installed (attach, update) or revoked (detach). |
| `TimedOut` | The deadline passed; `Status` is the last state observed. |
| `Terminal` | Installation failed or was withheld, or a later mutation superseded this one. It never turns into success. |

Detaching returns a receipt too; revocation is complete only when it reports `Revoked`. Providers can also be attached at creation through `SandboxSpec.Providers`.

## Update credentials

`UpdateAsync` returns one receipt per sandbox the provider is attached to; `WaitAllAsync` waits for all of them under one deadline.

[!code-csharp[](../snippets/Providers.cs#Update)]

## Export runtime credentials

<xref:OpenShell.IProviderClient.GetCredentialsAsync*> exports exactly the credential keys you name, or fails without a result. It requires a client authenticated with a trusted operator client certificate (`OU=operator`) and no bearer or edge token, and an explicit workspace. The gateway refreshes eligible missing or short-lived values first. Keep the values out of logs.

[!code-csharp[](../snippets/Providers.cs#Credentials)]

## Profiles

Profiles live in a workspace; `Profiles.Platform` is a view of the platform (global) profiles. `LintAsync` reports diagnostics without changing anything, `ImportAsync` adds profiles, and `UpdateAsync` replaces one by id, with a compare-and-swap on its resource version.

[!code-csharp[](../snippets/Providers.cs#Profiles)]

### Stable placeholders

Provider credentials reach the sandbox environment as opaque placeholders. By default each provider revision gets a new placeholder. A profile credential with `StablePlaceholder = true` keeps one identity-bound placeholder across value-only revisions, so the sandbox environment does not change when only the secret value does.

A stable placeholder needs at least one environment variable (`EnvVars`), and cannot be combined with gateway-managed refresh or a token grant. Because older gateways drop unknown fields silently, `ImportAsync`, `UpdateAsync`, and `LintAsync` first check that the gateway supports it and fail with `OpenShellErrorKind.Unimplemented` when it does not; <xref:OpenShell.LintProfilesResult.SupportsStablePlaceholder?displayProperty=nameWithType> reports support.

## Credential refresh

For credentials the gateway refreshes itself (for example OAuth2 tokens), `Refresh` reads the state of each credential, configures the strategy, forces a rotation, and removes the configuration.

[!code-csharp[](../snippets/Providers.cs#Refresh)]

Refresh strategies include the OAuth2 grants, Google service account JWTs, AWS STS, and, from OpenShell v0.1.10, GitHub App installation tokens (`RefreshStrategy.GitHubAppInstallation`): the gateway signs an app JWT and mints a scoped installation token, so the workload never sees the app's private key.

### JWT Bearer grants

From OpenShell v0.1.15, `RefreshStrategy.OAuth2JwtBearer` exchanges a signed JWT for an access token (RFC 7523). The provider's profile must declare the strategy, with the token URL and the `Audience` to sign; `ScopePlacement` puts the scopes in the request form (the default) or in the JWT. The provider needs no initial token, because the gateway mints the first one.

[!code-csharp[](../snippets/Providers.cs#JwtBearer)]

The material is `issuer`, `subject`, an RSA PEM `private_key`, and optionally `key_id`. A profile that does not declare the strategy fails with `Conflict`, and missing material with `InvalidArgument`. An older gateway rejects the strategy.

## Workspace secrets

A workspace secret (`client.Secrets`, <xref:OpenShell.ISecretClient>, new in OpenShell v0.1.10) stores a value once, such as an OAuth client secret, for many providers' refresh configuration to reference. OpenShell never injects secrets into sandboxes, and get and list never return their values. The gateway serves them only when it sets `enable_workspace_secrets = true` under `[openshell.gateway]`; otherwise the calls fail with `Conflict`.

[!code-csharp[](../snippets/Providers.cs#Secrets)]

- `RefreshUse` lists the token endpoints the value may be sent to. A secret without it is reveal-only and cannot be referenced from a refresh. Only an operator can change the list after creation (see below).
- `RefreshConfig.MaterialSecrets` maps material keys to secret names. Every key must also be in `SecretMaterialKeys`, so a gateway older than v0.1.10 rejects the request instead of ignoring the references. `refresh_token` cannot come from a secret, and AWS STS refresh cannot reference secrets yet.
- `DeleteAsync` fails with `Conflict` while a refresh references the secret, and a workspace cannot be deleted while it holds secrets. `Providers.Refresh.InlineSecretsAsync` copies the referenced values into the provider's own refresh material and drops the references.
- `RevealAsync` returns the value only to an operator mTLS client (`OU=operator`) on a gateway that also sets `enable_secret_reveal = true`, and every call is audited. <xref:OpenShell.SecretSpec>, <xref:OpenShell.SecretUpdate>, and <xref:OpenShell.SecretValue> never print values.

### Changing a secret's allowed endpoints

From OpenShell v0.1.12, an operator can replace the token endpoints a secret may be sent to without reading or rewriting its value, for example when an identity provider moves. `SetAllowedEndpointsAsync` takes the secret as last read and sends its id and resource version, so the gateway rejects the edit with `Conflict` if the secret changed or was deleted and recreated in between: read it again and retry.

[!code-csharp[](../snippets/Providers.cs#SecretEndpoints)]

- The list replaces the old one. An empty list removes refresh use, so the secret becomes reveal-only.
- Like `RevealAsync`, it needs an operator mTLS client (`OU=operator`) and a gateway that sets `enable_secret_endpoint_updates = true`; every call is audited. The gateway fails with `Conflict` when the setting is off.
- A removed endpoint stops new refresh bindings and the next token mint to it. Refreshes inlined with `InlineSecretsAsync` before the edit keep their own copy of the endpoints.
