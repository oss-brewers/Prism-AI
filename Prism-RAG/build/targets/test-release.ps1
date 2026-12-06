# The release tier (WP-9.12): the upgrade test and the restore drill (Category=Release), on Compose deployments of the
# images of this version, which ./build.ps1 images makes first (PRISMRAG_VERSION names them). PRISMRAG_UPGRADE_FROM names
# the previous release, whose images are pulled from PRISMRAG_IMAGE_PREFIX when this machine does not have them; without
# it, the upgrade test rolls this version onto itself. The release pipeline runs this tier; it needs Docker.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-TestTier -Context $Context -Tier 'Release'
