<!-- The template of the release notes of Prism-Agents (WP-9.6). build.ps1 release-notes (and build.ps1 release) fills every value in double
     braces from the release: the version, the commit and the date; the release's own words from build/release/notes/<version>.md, committed
     on the release commit before the tag; the packages and images with their digests; the state of their signatures; the work packages and
     the deviations of design/Prism-Agents/implementation/STATUS.md. This comment is not copied into the notes. -->
# Prism-Agents {{Version}}

Built from the tag `agents-v{{Version}}` at commit {{Commit}} on {{Date}}: {{From}}.

## Highlights

{{Highlights}}

## Packages

On nuget.org once the publish job has run; each with its symbol package (`.snupkg`), Source Link, `LICENSE`, `NOTICE` and
`THIRD-PARTY-NOTICES.txt`, and a CycloneDX bill of materials in the release's `bom/` folder.

{{Packages}}

## Images

Each published as one index of its platforms; a deployment pulls it by the index digest. Their CycloneDX bills of materials are in the
release's `images/` folder.

{{Images}}

## Signatures and provenance

{{Signing}}

The release's evidence: `package-check.md` (the content, licences, notices and vulnerabilities of the packages' graph), the bills of
materials, `provenance.intoto.json` (how each artefact was built, unsigned) and, from the pipeline, the signed build provenance attestation.

## Work packages

{{WorkPackages}}

## Deviations from the plan and the design

{{Deviations}}
