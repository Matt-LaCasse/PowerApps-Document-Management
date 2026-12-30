# Builds and signing

## Contributor builds

The [contributor guide](../CONTRIBUTING.md) describes local builds and tests. Plug-in and web-resource builds can run independently. The complete build packs and verifies managed and unmanaged ZIPs from the unpacked solution. See the contributor guide for development and official builds.

`build-plugins.ps1` and `build.ps1` default to `SigningMode=Development`. They create or reuse `.local/development.snk` when no key is supplied. No official key or environment credentials are required.

## Official assembly identity

`SigningMode=Official` requires an existing `SigningKeyPath` and an `ExpectedPublicKeyToken`. Missing inputs or a mismatched compiled identity fail the build. There is no fallback to development signing.

Official packages use public key token `afa001a03347422c`. Keep the signing identity stable across upgrades: a development-signed assembly has a different identity and cannot replace an officially signed installed assembly in place. Private signing keys are not included in this repository.

## Workflows

The GitHub Actions workflows are in `.github/workflows/`:

| Workflow | Runs | Purpose |
| --- | --- | --- |
| `ci.yml` | Pull requests and pushes to `main` | Build, test, check formatting, and pack development solutions using a generated key |
| `deploy.yml` | By hand on `main` | Import the officially signed unmanaged solution into the development environment. Overwrites changes that have not been exported |
| `export.yml` | By hand on `main` | Export the solution from the development environment to a branch for review |
| `release.yml` | By hand on `main`, after approval | Build the officially signed packages and, when **draft** is selected, create a draft release |

`release.yml` uses the version in `solution/DocumentManagement/src/Other/Solution.xml`. Publishing the draft creates the tag.

These settings are required in GitHub:

| Setting | Where | Value |
| --- | --- | --- |
| `RELEASE_KEY_BASE64` | Secret in the `document-management-dev` and `release` environments | The official signing key, base64 encoded |
| `DATAVERSE_URL` | Variable | Development environment URL |
| `AZURE_TENANT_ID` | Variable | Microsoft Entra tenant ID |
| `DEPLOY_CLIENT_ID` | Variable | Client ID of the deployment application, which needs a federated credential for the `document-management-dev` environment |

Forks can run `ci.yml` without any of these settings.

## Download verification

Compare downloaded artifacts with the release's `SHA256SUMS`, for example using PowerShell `Get-FileHash -Algorithm SHA256`. The release manifest also records the source snapshot and assembly identity.

Checksums detect differences from the published files. A .NET strong name identifies the assembly; it does not authenticate the release publisher. This beta does not provide a signed release attestation. Authentication certificates used by Dataverse and SharePoint are separate from assembly signing.
