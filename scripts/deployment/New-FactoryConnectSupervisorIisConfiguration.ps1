[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$SourceWebConfig,
    [Parameter(Mandatory=$true)][string]$OutputWebConfig
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$source = [IO.Path]::GetFullPath($SourceWebConfig)
$output = [IO.Path]::GetFullPath($OutputWebConfig)
if ($source.Equals($output,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $output)) {
    throw 'Use a new candidate file; live IIS configuration must not be overwritten.'
}
$xml = New-Object System.Xml.XmlDocument
$xml.XmlResolver = $null
$settings = New-Object System.Xml.XmlReaderSettings
$settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
$reader = [System.Xml.XmlReader]::Create($source,$settings)
try { $xml.Load($reader) } finally { $reader.Dispose() }
$rules = $xml.SelectSingleNode('/configuration/system.webServer/rewrite/rules')
if ($null -eq $rules) { throw 'Expected existing IIS rewrite rules.' }
$block = $rules.SelectSingleNode("rule[@name='Block Other API Routes']")
$workspace = $rules.SelectSingleNode("rule[@name='Block Restricted Workspaces']")
if ($null -eq $block -or $null -eq $workspace) { throw 'Expected Gajra deny rules not found.' }
if ($workspace.SelectSingleNode('match').GetAttribute('url') -ne '^(supervisor|masters|commissioning)(/.*)?$' -or
    $block.SelectSingleNode('match').GetAttribute('url') -ne '^api(/.*)?$') { throw 'Unexpected deny rule patterns.' }
$guid = '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}'
$machine = "api/supervisor/v1/machines/$guid/"
$read = $machine + "(entries|shift-targets|ideal-cycles|shift-completion|ideal-cycle-reviews|accepted-ideal-time|accepted-quality|approved-demo-evidence|shift-completion-readiness|declared-ideal-time|accepted-shift-production|quantity-source-cut|production-entries/$guid/qualification-readiness|reviews|revision-reviews|downtime-reviews|downtime-explanations|entries/$guid/revisions)"
$write = $machine + "(entries|shift-targets|ideal-cycles|shift-completion|ideal-cycle-reviews|entries/$guid/(review|revisions)|revisions/$guid/review|downtime-explanations(/$guid/review)?)"
function Add-ProxyRule([string]$Name,[string]$Pattern,[string]$Method,$Before) {
    if ($null -ne $rules.SelectSingleNode("rule[@name='$Name']")) { throw "Duplicate rule: $Name" }
    $rule = $xml.CreateElement('rule')
    $rule.SetAttribute('name',$Name)
    $rule.SetAttribute('stopProcessing','true')
    $match = $xml.CreateElement('match')
    $match.SetAttribute('url',$Pattern)
    [void]$rule.AppendChild($match)
    $conditions = $xml.CreateElement('conditions')
    $condition = $xml.CreateElement('add')
    $condition.SetAttribute('input','{REQUEST_METHOD}')
    $condition.SetAttribute('pattern',$Method)
    [void]$conditions.AppendChild($condition)
    [void]$rule.AppendChild($conditions)
    $action = $xml.CreateElement('action')
    $action.SetAttribute('type','Rewrite')
    $action.SetAttribute('url','http://127.0.0.1:3000/{R:0}')
    [void]$rule.AppendChild($action)
    [void]$rules.InsertBefore($rule,$Before)
}
Add-ProxyRule 'Allow Operational Workspace Pages' '^(supervisor|masters)(/.*)?$' '^(GET|HEAD)$' $workspace
Add-ProxyRule 'Allow Operational Reads' "^($read|api/supervisor/v1/(downtime-reasons(/all)?|parts|operations)|api/admin/v1/(parts|operations))$" '^GET$' $block
Add-ProxyRule 'Allow Operational Posts' "^$write$" '^POST$' $block
Add-ProxyRule 'Allow Operational Master Writes' '^(api/admin/v1/(parts|operations)|api/supervisor/v1/downtime-reasons/[^/]+)$' '^PUT$' $block
$stream = [IO.File]::Open($output,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
try { $xml.Save($stream) } finally { $stream.Dispose() }
Write-Host 'IIS candidate created. API authentication and role checks remain mandatory. No live IIS configuration changed.'
