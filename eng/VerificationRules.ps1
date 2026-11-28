function Read-VerifiedUiReport {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][DateTimeOffset]$StartedUtc,
        [Parameter(Mandatory)][int]$ExitCode
    )
    if ($ExitCode -ne 0) { throw "UI verification process failed (exit $ExitCode). See $Path" }
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "UI verification produced no report: $Path" }
    if ((Get-Item -LiteralPath $Path).LastWriteTimeUtc -lt $StartedUtc.UtcDateTime) {
        throw "UI verification report predates this process: $Path"
    }
    $report = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if ($report.success -isnot [bool] -or -not $report.success) { throw "UI verification did not report success: $Path" }
    $checks = @($report.checks)
    if ($checks.Count -eq 0) { throw "UI verification report has no checks: $Path" }
    foreach ($check in $checks) {
        if ($check.route -isnot [string] -or [string]::IsNullOrWhiteSpace($check.route)) {
            throw "UI verification contains an unnamed check: $Path"
        }
        if ($check.PSObject.Properties.Name -contains 'success') {
            if ($check.success -isnot [bool] -or -not $check.success) { throw "UI verification check failed: $($check.route). See $Path" }
        }
        elseif ($check.route -ne 'notification_registration' -or $check.available -isnot [bool] -or $check.fallback -isnot [bool] -or $check.available -eq $check.fallback) {
            throw "UI verification check has no valid success or notification fallback status: $($check.route). See $Path"
        }
    }
    $missingRoutes = @(@('frequency', 'kwic', 'plot', 'ngram', 'cluster', 'collocate', 'compare', 'keyword',
        'disk_corpus_frequency_page_and_kwic_reader', 'audit_result_view_paging_filter_and_export_snapshot', 'audit_kwic_policy_view_invalidation',
        'audit_sequence_boundaries_kwic_reader_workspace', 'audit_literal_star_and_open_slot_linkage',
        'audit_reader_restore_legacy_and_invalid_rule_fallback', 'audit_reader_restore_regex_timeout_fallback',
        'audit_reader_oversized_rules_preserve_source_workspace',
        'startup_failure_retry_completes_all_stages_and_activation',
        'settings_recovery_action_preserves_file_and_disabled_consent', 'settings_recovery_reload_restored_preferences',
        'final_default_workspace') |
        Where-Object { $_ -notin @($checks.route) })
    if ($missingRoutes.Count -gt 0) { throw "UI verification is incomplete (missing $($missingRoutes -join ', ')). See $Path" }
    return $report
}
