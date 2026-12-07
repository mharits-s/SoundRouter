# Code signing (free, via SignPath Foundation)

Windows Smart App Control only runs apps signed with a certificate from a trusted CA. There is no "Run anyway".
[SignPath Foundation](https://signpath.org/) signs open-source projects for free, with a certificate that SAC trusts.
The CI workflow (`.github/workflows/windows.yml`) already has the signing step; it switches on once you do the
one-time setup below. Until then it ships the unsigned exe.

## One-time setup (about 15 minutes, then wait for approval)

1. **Apply** at <https://signpath.org/apply>. Use the repo `https://github.com/mharits-s/SoundRouter`
   (MIT licensed, public). Mention it is a free, open-source Windows audio router. Approval is done by people, so it can take days.
2. When approved, in the SignPath web app create:
   - a **project** with slug `soundrouter`, connected to GitHub (it asks you to install the SignPath GitHub app / trusted build system),
   - an **artifact configuration** (the default for the project) with this content:
     ```xml
     <artifact-configuration xmlns="http://signpath.io/artifact-configuration/v1">
       <zip-file>
         <pe-file path="SoundRouter.exe">
           <authenticode-sign/>
         </pe-file>
       </zip-file>
     </artifact-configuration>
     ```
   - two **signing policies**: `test-signing` (self-signed test certificate, for ordinary pushes) and
     `release-signing` (the real certificate, for `win-v*` tags). Only `release-signing` produces an exe that SAC accepts.
3. In GitHub, repo **Settings → Secrets and variables → Actions**:
   - Secret `SIGNPATH_API_TOKEN`: a SignPath API token (user with submitter rights on the project).
   - Variable `SIGNPATH_ORGANIZATION_ID`: your SignPath organization id (shown in the SignPath URL / org settings).
4. Release: `git tag win-v0.1.1 && git push origin win-v0.1.1`. The workflow builds, SignPath signs, and the signed
   `SoundRouter.exe` is attached to the release. Update the download link in the README to the new tag.

If SignPath asks for approval of each release, approve it in their web app; the workflow waits for it.

## Conditions of the free program

- The README must carry the code signing policy statement (already added to the root `README.md`).
- Only open-source code you build in GitHub Actions is signed; the exe must come from this repo's CI, not a local build.

## Check the result

Right-click `SoundRouter.exe` → Properties → **Digital Signatures**: it should list SignPath Foundation.
