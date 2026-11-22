[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'VerificationRules.ps1')
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$outputRoot = Join-Path $projectRoot ('verification/verification-rules/' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
[IO.Directory]::CreateDirectory($outputRoot) | Out-Null
$startedUtc = [DateTimeOffset]::UtcNow.AddSeconds(-1)
$results = [Collections.Generic.List[object]]::new()

function Write-RuleFixture([string]$Name, [object]$Report) {
    $path = Join-Path $outputRoot ($Name + '.json')
    [IO.File]::WriteAllText($path, ($Report | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
    return $path
}
function Expect-Rejected([string]$Name, [string]$Path, [string]$Reason, [int]$ExitCode = 0) {
    try {
        $null = Read-VerifiedUiReport -Path $Path -StartedUtc $startedUtc -ExitCode $ExitCode
    }
    catch {
        if ($_.Exception.Message -notmatch $Reason) { throw "Unexpected rejection for ${Name}: $($_.Exception.Message)" }
        $results.Add([ordered]@{ name = $Name; passed = $true; rejected = $true; reason = $_.Exception.Message })
        return
    }
    throw "The UI verification gate incorrectly accepted $Name."
}

$checks = @('frequency', 'kwic', 'plot', 'ngram', 'cluster', 'collocate', 'compare', 'keyword',
    'audit_result_view_paging_filter_and_export_snapshot', 'audit_kwic_policy_view_invalidation',
    'audit_sequence_boundaries_kwic_reader_workspace', 'audit_literal_star_and_open_slot_linkage',
    'audit_reader_restore_legacy_and_invalid_rule_fallback', 'audit_reader_restore_regex_timeout_fallback',
    'audit_reader_oversized_rules_preserve_source_workspace',
    'startup_failure_retry_completes_all_stages_and_activation',
    'settings_recovery_action_preserves_file_and_disabled_consent', 'settings_recovery_reload_restored_preferences',
    'final_default_workspace') |
    ForEach-Object { [ordered]@{ route = $_; success = $true } }
$valid = [ordered]@{ success = $true; checks = @($checks) + @([ordered]@{ route = 'notification_registration'; available = $false; fallback = $true }) }
$validPath = Write-RuleFixture -Name 'valid' -Report $valid
$accepted = Read-VerifiedUiReport -Path $validPath -StartedUtc $startedUtc -ExitCode 0
if ($accepted.success -ne $true) { throw 'A complete valid report was not accepted.' }
$results.Add([ordered]@{ name = 'complete_with_notification_fallback'; passed = $true; rejected = $false })

Expect-Rejected -Name 'missing_report' -Path (Join-Path $outputRoot 'missing.json') -Reason 'no report'
$stalePath = Write-RuleFixture -Name 'stale' -Report $valid
[IO.File]::SetLastWriteTimeUtc($stalePath, $startedUtc.UtcDateTime.AddMinutes(-10))
Expect-Rejected -Name 'stale_success_report' -Path $stalePath -Reason 'predates'
Expect-Rejected -Name 'nonzero_process_exit' -Path $validPath -Reason 'process failed' -ExitCode 1
Expect-Rejected -Name 'overall_failure' -Path (Write-RuleFixture -Name 'failed' -Report @{ success = $false; checks = $checks }) -Reason 'did not report success'
Expect-Rejected -Name 'string_instead_of_boolean' -Path (Write-RuleFixture -Name 'string-success' -Report @{ success = 'true'; checks = $checks }) -Reason 'did not report success'
Expect-Rejected -Name 'failed_individual_check' -Path (Write-RuleFixture -Name 'failed-check' -Report @{ success = $true; checks = @($checks) + @(@{ route = 'extra'; success = $false }) }) -Reason 'check failed'
Expect-Rejected -Name 'missing_workflow_end' -Path (Write-RuleFixture -Name 'incomplete' -Report @{ success = $true; checks = @($checks | Where-Object route -ne 'final_default_workspace') }) -Reason 'incomplete'
Expect-Rejected -Name 'missing_audit_paging_regression' -Path (Write-RuleFixture -Name 'missing-audit-paging' -Report @{ success = $true; checks = @($checks | Where-Object route -ne 'audit_result_view_paging_filter_and_export_snapshot') }) -Reason 'incomplete'
foreach ($route in @('audit_sequence_boundaries_kwic_reader_workspace', 'audit_literal_star_and_open_slot_linkage',
    'audit_reader_restore_legacy_and_invalid_rule_fallback', 'audit_reader_restore_regex_timeout_fallback',
    'audit_reader_oversized_rules_preserve_source_workspace',
    'startup_failure_retry_completes_all_stages_and_activation',
    'settings_recovery_action_preserves_file_and_disabled_consent', 'settings_recovery_reload_restored_preferences')) {
    Expect-Rejected -Name ('missing_' + $route) -Path (Write-RuleFixture -Name ('missing-' + $route) -Report @{ success = $true; checks = @($checks | Where-Object route -ne $route) }) -Reason 'incomplete'
}
Expect-Rejected -Name 'unrecognized_status' -Path (Write-RuleFixture -Name 'unknown-status' -Report @{ success = $true; checks = @($checks) + @(@{ route = 'extra'; available = $false; fallback = $true }) }) -Reason 'no valid success'
$malformedPath = Join-Path $outputRoot 'malformed.json'
[IO.File]::WriteAllText($malformedPath, '{broken')
Expect-Rejected -Name 'malformed_json' -Path $malformedPath -Reason 'JSON|Json|Unexpected'

$reportPath = Join-Path $outputRoot 'results.json'
[IO.File]::WriteAllText($reportPath, (@{ success = $true; checks = $results; applicationStarted = $false } | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
[pscustomobject]@{ Success = $true; Checks = $results.Count; Report = $reportPath; ApplicationStarted = $false }
