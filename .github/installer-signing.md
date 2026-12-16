# Windows updater signing

Keep this workflow on a task branch until enrollment is complete. Tagged builds require signing. Branch builds
stay unsigned, use no signing credentials and cannot publish. Existing release assets stay unchanged.

## Before the first signed tag

1. Resolve the antivirus investigation in #222. Review the updater source and release build inputs. A matching
   ZIP digest confirms which file was distributed. It cannot establish safety.
2. Apply to [SignPath Foundation](https://signpath.org/terms.html) for the project-owned updater. Disclose the fork
   and the bundled game references. Confirm eligibility and the approved signing scope with the Foundation.
   Publish the required code signing policy, team roles, privacy disclosures, credit and uninstall instructions
   on the project and release pages before using its certificate.
3. Configure the [GitHub integration](https://docs.signpath.io/trusted-build-systems/github) for this repository,
   the .NET workflow and protected version tags on GitHub-hosted runners. Restrict tag creation, movement and
   deletion. Require independent manual approval of each release signing request. Review the tag, commit, build
   provenance and detection reports before approval.
4. Configure a default ZIP artifact with exactly one root file, FinishingBusinessInstaller.exe. Require Authenticode
   with a trusted timestamp, product name "Finishing Business" and the release version. Preserve the root filename.
   The mod DLL and third-party binaries are outside this signing request.
5. In the tag-restricted GitHub environment named **release**, set the submitter-only secret
   `SIGNPATH_API_TOKEN` and variables `SIGNPATH_ORGANIZATION_ID`, `SIGNPATH_PROJECT_SLUG`,
   `SIGNPATH_SIGNING_POLICY_SLUG` and `SIGNPATH_CERT_SHA256`. The last value is the approved leaf certificate's
   SHA-256 fingerprint (64 hex characters, no separators). Obtain it independently from the provider. Verify any
   replacement certificate before updating this pin. Keep approval credentials outside Actions.

## Release checks

The sign job waits up to two hours for approval. A rejection, timeout, invalid signature or mismatched certificate
stops publication. Check the original request before retrying. Never substitute an unsigned helper. Re-run a failed
job only while the upstream artifacts still exist (five days). If no release exists and the inputs expired, rebuild
from the verified tag. After publication, retry only a failed version bump.

Compare the SHA-256 of the helper extracted from the published ZIP with the sign job summary. Use that hash for
VirusTotal lookup and vendor follow-up. Confirm approval before submitting any new binary externally.
