# Public beta: 0.2.0

Power Apps Document Management provisions SharePoint folders from Dataverse records and manages library access through Dataverse teams. Source is available under Apache 2.0.

## Included in this beta

- Conditional folder templates with draft, preview, and publication workflows.
- Multiple document destinations and reuse of existing managed folders during replay or a re-run.
- Team-based Read and Contribute library policies with membership reconciliation.
- Work inspection in Monitor, with retry, cancellation, and re-runs.
- A fix for registered-team deletion failing during the worker's retirement update.

## What is new in 0.2.0

Earlier releases were published as Ascentix Documents. This release has a new solution, publisher and table prefix, so 0.1.0.x installations cannot be upgraded in place.

## Installation

Use `DocumentManagement_0.2.0.0_managed.zip` for evaluation. The unmanaged solution and source archive are provided for development. Follow the [installation guide](customer-installation.md) to configure application identities, connections, worker roles, runtime, and tables.

Official packages use a stable assembly signing identity. Local builds use a development key and cannot replace an officially signed assembly in place. The release manifest and SHA-256 checksums identify the supplied artifacts; checksums are not a signed release attestation.

## Beta limitations

- Sustained high-volume capacity has not been established. Start with a small template and disposable records in an evaluation environment.
- Managed import and upgrade are verified with a development-signed package only. The officially signed package has not been imported.
- A team whose access is managed by a 0.1.0.x installation on the same SharePoint site cannot be given access by this version until the Dataverse team is renamed. Apply access stops because the SharePoint group name is already in use.
- Uninstall, including removal of the application-created event steps, is not verified.
- Support for B2B guests, Entra and Microsoft 365 group teams, and government clouds (GCC High, DoD and 21Vianet) is built in. Further testing is ongoing, as these are more complex areas.
- Recovery from lost acknowledgements and ambiguous external writes, certificate rotation, and disaster recovery have not been rehearsed live.
- Large membership pagination and team deletion across multiple active library grants require further validation. A team with more people than one access run can store (roughly 2,000) keeps its group members as they are, with a notice; use an Entra or Microsoft 365 group team for larger teams.

## Known issues

- After upgrading, reload the Documents admin page without the browser cache (Ctrl+Shift+R) until the left menu shows Folder templates, Sites & access, Monitor and Settings. It can take more than one reload.
- Leaving the template editor through the app's left menu or the browser's Back button does not ask about unsaved edits. Edits autosave about 1.5 seconds after you stop typing; edits that cannot be saved yet (an incomplete condition, or a new template without a name) are lost.
- Monitor refuses a whole list when you cannot read the table of one of its records, and **Not captured** shows 0 unless you can read System Jobs at organization level.
- Operators see approximate record counts for template re-runs, from Dataverse's daily row count, even without read access to that table.
- The re-run option when publishing is not blocked for a template that is off or past its Active until date; the re-run then stops at once and Monitor says why.
- Records whose folders were made before their SharePoint site was validated don't appear in the Documents tab (and stay hidden with the form script) until their folders are planned again: use **Re-run for existing records…** on their template.
- Opening a record's Documents tab before its folders exist makes Dynamics create its own folder, unless the form has the Documents form script. See [Hide the Documents tab until folders exist](customer-installation.md#hide-the-documents-tab-until-folders-exist).

See [operations](operations.md) for ongoing administration and [record changes](record-update-processing.md) for applying a template to existing records.
