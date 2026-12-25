# REVIEW-ONLY candidate. Do not execute before independent review, private project
# approval, free-credit check, exact source/branch approval, and Windows/SDK admission.
# Single original worker group only; independently reviewed synthetic seeder required.
[CmdletBinding()]
param(
    [switch]$ManualApproved,
    [Parameter(Mandatory=$true)][string]$ApprovedBranch,
    [Parameter(Mandatory=$true)][string]$ApprovedCommit,
    [Parameter(Mandatory=$true)][string]$ApprovedSdk,
    [Parameter(Mandatory=$true)][string]$ApprovedImage
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = $null
$work = $null
$receiptDir = $null
$master = $null
$ledger = $null
$overall = 1
$safeStage = 'manual-provenance'
$toolLog = $null
$approvedManifestSha = '13ecdb6014cfd847f063d6a7b71d14b7e49c0420aded7b617e202eb062f73425'
$approvedArchiveSha = '93f5fdb0c94375cdeddf4fea371f6c47a3af5320890f582dee948e827bf2ae9a'
$approvedBranchLiteral = 'draft/kafe2-phase13-worker-93f5fdb0c943'
$dbPattern = '\AKafe2_Demo_[a-f0-9]{12}\z'
$instanceName = '(localdb)\MSSQLLocalDB'

function Require([bool]$Check, [string]$Failure) {
    if (-not $Check) { throw $Failure }
}
function HashFile([string]$Path) {
    return (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash.ToLowerInvariant()
}
function EnvValue([string]$Name) {
    return [Environment]::GetEnvironmentVariable($Name, 'Process')
}
function Exact([string]$A, [string]$B) {
    return [StringComparer]::Ordinal.Equals($A, $B)
}
function Native([string]$Exe, [string[]]$Arguments, [string]$LogTag) {
    # Do not expose raw build/tool logs or arguments to CircleCI console/artifacts.
    Require ($LogTag -match '\A[a-z0-9-]+\z') 'invalid-log-tag'
    Require ([IO.Path]::IsPathRooted($Exe) -and (Test-Path -LiteralPath $Exe -PathType Leaf)) 'native-tool-path-missing'
    CheckNoRedirect $toolLog
    $log = Join-Path $toolLog "$LogTag.log"
    Require (-not (Test-Path -LiteralPath $log)) 'native-log-path-exists'
    # In Windows PowerShell, stderr from a native process can be represented as an
    # ErrorRecord. Preserve a nonzero native exit without emitting stderr to the job.
    $priorPreference=$ErrorActionPreference
    try {
        $ErrorActionPreference='Continue'
        $global:LASTEXITCODE = -1
        & $Exe @Arguments *> $log
        return [int]$LASTEXITCODE
    } finally { $ErrorActionPreference=$priorPreference }
}
function GitValue([string[]]$Arguments) {
    $global:LASTEXITCODE = 0
    $value = @(& git.exe @Arguments 2>$null)
    Require ($LASTEXITCODE -eq 0 -and $value.Count -eq 1) 'git-value-unavailable'
    return $value[0].ToString().Trim()
}
function CheckNoRedirect([string]$Path) {
    $it = Get-Item -LiteralPath $Path -Force
    Require (-not [bool]($it.Attributes -band [IO.FileAttributes]::ReparsePoint)) 'reparse-point-denied'
}
function CheckSource([string]$Root, $Manifest, [bool]$RequireExactTree) {
    $seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    Require ($Manifest.files.Count -eq 767 -and [int]$Manifest.source_count -eq 767) 'source-count'
    foreach ($entry in $Manifest.files) {
        $rel = [string]$entry.path
        Require ($rel -cmatch '\A(?:src|tests)/[A-Za-z0-9_./-]+\z' -and $rel -notmatch '(?:^|/)\.\.?(/|$)|//' -and $seen.Add($rel)) 'manifest-path-denied'
        Require ([string]$entry.sha256 -cmatch '\A[a-f0-9]{64}\z') 'manifest-hash-format'
        $segments = $rel.Split('/')
        $current = $Root
        foreach ($part in $segments) {
            $current = Join-Path $current $part
            CheckNoRedirect $current
        }
        Require (Test-Path -LiteralPath $current -PathType Leaf) 'source-file-missing'
        Require (Exact (HashFile $current) ([string]$entry.sha256)) 'source-file-hash-mismatch'
    }
    if ($RequireExactTree) {
        # Reject additional source/build configuration, alternate source, symlinks, or
        # ignored files in these directories. Never use recursive traversal through links.
        $stack = [System.Collections.Generic.Stack[string]]::new()
        foreach ($top in @('src','tests')) {
            $p = Join-Path $Root $top
            CheckNoRedirect $p
            $stack.Push($p)
        }
        $count = 0
        while ($stack.Count -gt 0) {
            foreach ($item in @(Get-ChildItem -Force -LiteralPath ($stack.Pop()))) {
                Require (-not [bool]($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) 'source-reparse-denied'
                if ($item.PSIsContainer) { $stack.Push($item.FullName); continue }
                $count++
                $relative = $item.FullName.Substring($Root.TrimEnd('\').Length + 1).Replace('\','/')
                Require ($seen.Contains($relative)) 'extra-source-file-denied'
            }
        }
        Require ($count -eq 767) 'tree-count-mismatch'
    }
}
function FreshConnection([string]$Name) {
    Require ($Name -ceq 'master' -or $Name -cmatch $dbPattern) 'invalid-local-catalog'
    $b = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    $b.DataSource = $instanceName
    $b.InitialCatalog = $Name
    $b.IntegratedSecurity = $true
    $b.TrustServerCertificate = $true
    $b.ConnectTimeout = 15
    $b.Pooling = $false
    $b.ApplicationName = 'KAFE2-isolated-worker-review'
    return ([System.Data.SqlClient.SqlConnection]::new($b.ConnectionString))
}
function ConfirmLocal($Connection, [string]$ExpectedDb) {
    $cmd = $Connection.CreateCommand()
    try {
        $cmd.CommandText = "SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB')), DB_NAME(), CONVERT(nvarchar(64),SERVERPROPERTY('ProductVersion'))"
        $r = $cmd.ExecuteReader()
        try {
            Require ($r.Read() -and -not $r.IsDBNull(0) -and $r.GetInt32(0) -eq 1 -and (Exact ($r.GetString(1)) $ExpectedDb)) 'not-native-localdb'
            $version = $r.GetString(2)
            Require ($version -cmatch '\A[0-9]+(?:\.[0-9]+){1,4}\z') 'localdb-version-format'
            return $version
        } finally { $r.Dispose() }
    } finally { $cmd.Dispose() }
}
function CatalogIdentity([string]$Name) {
    Require ($Name -cmatch $dbPattern) 'catalog-identity-denied'
    $c = $master.CreateCommand()
    try {
        $c.CommandText = 'SELECT database_id, create_date, CASE WHEN owner_sid=SUSER_SID() THEN 1 ELSE 0 END FROM sys.databases WHERE name=@n'
        [void]$c.Parameters.Add('@n',[System.Data.SqlDbType]::NVarChar,128)
        $c.Parameters['@n'].Value = $Name
        $r = $c.ExecuteReader()
        try {
            if (-not $r.Read()) { return $null }
            return [pscustomobject]@{ Id=$r.GetInt32(0); Created=$r.GetDateTime(1); IsOwner=($r.GetInt32(2)-eq 1) }
        } finally { $r.Dispose() }
    } finally { $c.Dispose() }
}
function CreateOwnedCatalog([string]$Name) {
    Require ($Name -cmatch $dbPattern) 'catalog-create-denied'
    Require ($null -eq (CatalogIdentity $Name)) 'catalog-already-exists'
    $c = $master.CreateCommand()
    try {
        $c.CommandTimeout = 60
        $c.CommandText = "CREATE DATABASE [$Name]"
        [void]$c.ExecuteNonQuery()
    } finally { $c.Dispose() }
    $id = CatalogIdentity $Name
    Require ($null -ne $id -and $id.IsOwner) 'catalog-ownership-unproven'
    return $id
}
function DropOwnedCatalog([string]$Name, $Claim) {
    Require ($Name -cmatch $dbPattern -and $null -ne $Claim -and $Claim.IsOwner) 'cleanup-no-ownership-proof'
    $fresh = CatalogIdentity $Name
    Require ($null -ne $fresh -and $fresh.IsOwner -and $fresh.Id -eq $Claim.Id -and $fresh.Created -eq $Claim.Created) 'cleanup-identity-changed'
    $c = $master.CreateCommand()
    try {
        $c.CommandTimeout = 60
        # Only the exact internally-generated, pre-create-absent, owned catalog is targeted.
        $c.CommandText = "ALTER DATABASE [$Name] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$Name]"
        [void]$c.ExecuteNonQuery()
    } finally { $c.Dispose() }
    Require ($null -eq (CatalogIdentity $Name)) 'cleanup-catalog-still-present'
}
function MigrationIds($Manifest, [string]$Folder) {
    Require ($Folder -in @('Persistence','Growth','RestaurantWeb')) 'migration-folder'
    $prefix = "src/Kafe2.Infrastructure/$Folder/Migrations/"
    $ids = @($Manifest.files | ForEach-Object { [string]$_.path } | Where-Object {
        $_.StartsWith($prefix,[StringComparison]::Ordinal) -and $_.Substring($prefix.Length) -cmatch '\A[0-9]{14}_[A-Za-z0-9_]+\.cs\z'
    } | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) } | Sort-Object)
    $expected = if ($Folder -ceq 'Persistence') { 39 } elseif ($Folder -ceq 'Growth') { 19 } else { 13 }
    Require ($ids.Count -eq $expected) 'migration-list-count'
    return $ids
}
function CheckMigrations([string]$Name, [string]$Folder, [string[]]$Expected) {
    Require ($Folder -in @('Persistence','Growth','RestaurantWeb'))  'migration-history-folder'
    $conn = FreshConnection $Name
    try {
        $conn.Open()
        [void](ConfirmLocal $conn $Name)
        $cmd = $conn.CreateCommand()
        try {
            if ($Folder -ceq 'Growth') { $cmd.CommandText = 'SELECT MigrationId FROM v2.__GrowthMigrationsHistory ORDER BY MigrationId' }
            elseif ($Folder -ceq 'RestaurantWeb') { $cmd.CommandText = 'SELECT MigrationId FROM dbo.__KafeV3WebMigrationsHistory ORDER BY MigrationId' }
            else { $cmd.CommandText = 'SELECT MigrationId FROM dbo.__EFMigrationsHistory ORDER BY MigrationId' }
            $r = $cmd.ExecuteReader()
            $ids = [System.Collections.Generic.List[string]]::new()
            try { while ($r.Read()) { $ids.Add($r.GetString(0)) } } finally { $r.Dispose() }
            Require ($ids.Count -eq $Expected.Count) 'migration-history-count'
            for ($i=0; $i -lt $Expected.Count; $i++) {
                Require (Exact $ids[$i] $Expected[$i]) 'migration-history-identity'
            }
        } finally { $cmd.Dispose() }
    } finally { $conn.Dispose() }
}
function ClearFixtureEnv {
    foreach ($n in @('KAFE2_DESIGN_SQL','KAFE2_V2_LOCALDB','KAFE2_V3_WEB_LOCALDB','KAFE2_OPERATIONAL_LEDGER_DB')) {
        [Environment]::SetEnvironmentVariable($n,$null,'Process')
    }
}
function CheckClaim([string]$Name, $Claim) {
    Require ($null -ne $Claim -and $Claim.IsOwner) 'missing-owned-claim'
    $fresh=CatalogIdentity $Name
    Require ($null -ne $fresh -and $fresh.IsOwner -and $fresh.Id -eq $Claim.Id -and $fresh.Created -eq $Claim.Created) 'catalog-claim-changed'
}
function CheckSeedReceipt([string]$Name, $Claim) {
    CheckClaim $Name $Claim
    $conn=FreshConnection $Name
    try {
        $conn.Open(); [void](ConfirmLocal $conn $Name)
        $cmd=$conn.CreateCommand()
        try {
            $cmd.CommandText='SELECT COUNT(*) FROM dbo.Branches WHERE BusinessReview=1 AND MapReview=1 AND OwnerAcceptance=1'
            Require ([int]$cmd.ExecuteScalar() -eq 2) 'seed-approved-branches'
            $cmd.CommandText='SELECT COUNT(*) FROM dbo.Branches'
            Require ([int]$cmd.ExecuteScalar() -eq 2) 'seed-total-branches'
            $cmd.CommandText='SELECT COUNT(*) FROM v3.ModelOperationalBudgetPolicies'
            Require ([int]$cmd.ExecuteScalar() -eq 0) 'seed-policies-not-empty'
            $cmd.CommandText='SELECT COUNT(*) FROM v3.ModelOperationalBudgetLeases'
            Require ([int]$cmd.ExecuteScalar() -eq 0) 'seed-leases-not-empty'
        } finally { $cmd.Dispose() }
    } finally { $conn.Dispose() }
    CheckClaim $Name $Claim
}
function SaveLedger {
    # Allowlisted values only; never copy a raw log/TRX, source, or database file.
    CheckNoRedirect $receiptDir
    $ownedReceipt = Join-Path $receiptDir 'phase13-worker-receipt.json'
    if (Test-Path -LiteralPath $ownedReceipt) { CheckNoRedirect $ownedReceipt }
    ($ledger | ConvertTo-Json -Depth 20) | Set-Content -LiteralPath $ownedReceipt -Encoding UTF8
}
function ReadStrictTrx([string]$File, [string]$MethodFqn, [string]$AssemblyPath, [int]$ExpectedRows) {
    Require (Test-Path -LiteralPath $File -PathType Leaf) 'trx-missing'
    Require ((Get-Item -LiteralPath $File).Length -gt 0 -and (Get-Item -LiteralPath $File).Length -lt 4000000) 'trx-size'
    $settings = New-Object System.Xml.XmlReaderSettings
    $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $settings.MaxCharactersInDocument = 4000000
    $reader = [System.Xml.XmlReader]::Create($File,$settings)
    $doc = New-Object System.Xml.XmlDocument
    $doc.XmlResolver = $null
    try { $doc.Load($reader) } finally { $reader.Dispose() }
    $ns = [System.Xml.XmlNamespaceManager]::new($doc.NameTable)
    $ns.AddNamespace('t','http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $root = $doc.SelectSingleNode('/t:TestRun',$ns)
    Require ($null -ne $root) 'trx-root'
    $summary = $root.SelectSingleNode('t:ResultSummary',$ns)
    Require ($null -ne $summary -and $summary.GetAttribute('outcome') -in @('Completed','Passed')) 'trx-run-outcome'
    $c = $summary.SelectSingleNode('t:Counters',$ns)
    Require ($null -ne $c) 'trx-counters-missing'
    foreach ($k in @('total','executed','passed')) {
        Require ($c.GetAttribute($k) -ceq $ExpectedRows.ToString([Globalization.CultureInfo]::InvariantCulture)) 'trx-expected-counters-mismatch'
    }
    foreach ($k in @('failed','error','timeout','aborted','inconclusive','passedButRunAborted','notRunnable','notExecuted','disconnected','warning','completed','inProgress','pending')) {
        Require ($c.GetAttribute($k) -ceq '0') 'trx-nonpass-counter'
    }
    $rows = @($root.SelectNodes('t:Results/t:UnitTestResult',$ns))
    $everyResult = @($root.SelectNodes('t:Results/*',$ns))
    Require ($rows.Count -eq $ExpectedRows -and $everyResult.Count -eq $ExpectedRows) 'trx-result-count'
    $defs = @($root.SelectNodes('t:TestDefinitions/t:UnitTest',$ns))
    Require ($defs.Count -ge 1 -and $defs.Count -le $ExpectedRows) 'trx-definition-count'
    $defMap = @{}
    $lastDot = $MethodFqn.LastIndexOf('.')
    $expectedClass = $MethodFqn.Substring(0,$lastDot)
    $expectedMethod = $MethodFqn.Substring($lastDot+1)
    foreach ($def in $defs) {
        $id = $def.GetAttribute('id')
        Require ($id -match '\A[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}\z' -and -not $defMap.ContainsKey($id)) 'trx-definition-id'
        $tm = $def.SelectSingleNode('t:TestMethod',$ns)
        Require ($null -ne $tm -and (Exact ($tm.GetAttribute('className')) $expectedClass) -and (Exact ($tm.GetAttribute('name')) $expectedMethod)) 'trx-definition-method'
        $codeBase = $tm.GetAttribute('codeBase')
        Require ([IO.Path]::IsPathRooted($codeBase) -and [StringComparer]::OrdinalIgnoreCase.Equals([IO.Path]::GetFullPath($codeBase),[IO.Path]::GetFullPath($AssemblyPath))) 'trx-assembly-mismatch'
        $defMap[$id] = $def
    }
    $used = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $exec = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $tuples = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $projected = [System.Collections.Generic.List[object]]::new()
    foreach ($row in $rows) {
        $execution = $row.GetAttribute('executionId')
        $testId = $row.GetAttribute('testId')
        Require ($execution -match '\A[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}\z' -and $exec.Add($execution)) 'trx-execution-identity'
        Require ($defMap.ContainsKey($testId) -and $row.GetAttribute('outcome') -ceq 'Passed') 'trx-row-not-passed'
        [void]$used.Add($testId)
        $display = $row.GetAttribute('testName')
        $tuple = $null
        if ($ExpectedRows -eq 1) { Require (Exact $display $MethodFqn) 'trx-fact-display-identity' }
        else {
            $prefix = "$MethodFqn("
            Require ($display.StartsWith($prefix,[StringComparison]::Ordinal)) 'trx-theory-method-display'
            $suffix = $display.Substring($prefix.Length)
            $m = [regex]::Match($suffix,'\Adecline:\s*(true|false),\s*expire:\s*(true|false),\s*atomic:\s*(true|false),\s*withService:\s*(true|false)\s*\)\z',[Text.RegularExpressions.RegexOptions]::IgnoreCase)
            Require ($m.Success) 'trx-theory-row-format-unknown'
            $tuple = -join @(1..4 | ForEach-Object { if ($m.Groups[$_].Value -ieq 'true') { 'T' } else { 'F' } })
            Require ($tuple -cin @('FFFF','TFFF','TTFF','TFTF','FFTT') -and $tuples.Add($tuple)) 'trx-theory-row-not-exact'
        }
        $duration = $row.GetAttribute('duration')
        Require ($duration -match '\A[0-9.:]+\z' -and $duration.Length -lt 40) 'trx-duration-format'
        $projected.Add([ordered]@{ testId=$testId; executionId=$execution; method=$MethodFqn; theoryTuple=$tuple; outcome='Passed'; duration=$duration })
    }
    Require ($used.Count -eq $defs.Count) 'trx-unused-definition'
    if ($ExpectedRows -eq 5) { Require ($tuples.Count -eq 5) 'trx-theory-coverage' }
    return [ordered]@{ total=$ExpectedRows; executed=$ExpectedRows; passed=$ExpectedRows; failed=0; skipped=0; rows=@($projected.ToArray()) }
}


function ReadObservedTrx([string]$File, [string]$MethodFqn, [string]$AssemblyPath, [int]$ExpectedRows) {
    # Diagnostic projection only. A zero exit and ReadStrictTrx + cleanup remain mandatory.
    # Never project or emit StdOut, StdErr, messages, stack traces, arbitrary display strings,
    # file paths, connection strings, or unrecognized methods/results.
    Require (Test-Path -LiteralPath $File -PathType Leaf) 'observed-trx-missing'
    CheckNoRedirect $File
    Require ((Get-Item -LiteralPath $File).Length -gt 0 -and (Get-Item -LiteralPath $File).Length -lt 4000000) 'observed-trx-size'
    $settings=New-Object System.Xml.XmlReaderSettings
    $settings.DtdProcessing=[System.Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver=$null
    $settings.MaxCharactersInDocument=4000000
    $reader=[System.Xml.XmlReader]::Create($File,$settings)
    $doc=New-Object System.Xml.XmlDocument
    $doc.XmlResolver=$null
    try { $doc.Load($reader) } finally { $reader.Dispose() }
    $ns=[System.Xml.XmlNamespaceManager]::new($doc.NameTable)
    $ns.AddNamespace('t','http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $root=$doc.SelectSingleNode('/t:TestRun',$ns)
    Require ($null -ne $root) 'observed-trx-root'
    $observed=[ordered]@{ diagnosticOnly=$true; expectedMethod=$MethodFqn; expectedRows=$ExpectedRows; reportedRunOutcome='missing-or-unrecognized'; reportedCounters=[ordered]@{}; exactKnownMethodRows=@(); foreignOrUnrecognizedRows=0; unsupportedRowCount=$false; identityCoverage='none' }
    $summary=$root.SelectSingleNode('t:ResultSummary',$ns)
    $knownOutcomes=@('Passed','Failed','Completed','Error','Aborted','Inconclusive','NotRunnable','NotExecuted','Disconnected','Timeout','Warning','Pending','InProgress','Skipped','PassedButRunAborted')
    if ($null -ne $summary) {
        $rawOutcome=$summary.GetAttribute('outcome')
        if ($knownOutcomes -ccontains $rawOutcome) { $observed.reportedRunOutcome=$rawOutcome }
        $c=$summary.SelectSingleNode('t:Counters',$ns)
        if ($null -ne $c) {
            foreach ($k in @('total','executed','passed','failed','error','timeout','aborted','inconclusive','passedButRunAborted','notRunnable','notExecuted','disconnected','warning','completed','inProgress','pending')) {
                $rawCount=$c.GetAttribute($k)
                if ($rawCount -cmatch '\A[0-9]{1,6}\z') { $observed.reportedCounters[$k]=[int]$rawCount }
            }
        }
    }
    $rows=@($root.SelectNodes('t:Results/t:UnitTestResult',$ns))
    $defs=@($root.SelectNodes('t:TestDefinitions/t:UnitTest',$ns))
    # Never enumerate a broad/unexpected execution's data.
    if ($rows.Count -gt 32 -or $defs.Count -gt 32) { 
        $observed.unsupportedRowCount=$true; return $observed
    }
    $lastDot=$MethodFqn.LastIndexOf('.')
    $expectedClass=$MethodFqn.Substring(0,$lastDot)
    $expectedMethod=$MethodFqn.Substring($lastDot+1)
    $knownIds=@{}
    $duplicateIds=@{}
    foreach ($def in $defs) {
        $id=$def.GetAttribute('id')
        if ($id -notmatch '\A[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}\z') { continue }
        if ($duplicateIds.ContainsKey($id)) { continue }
        if ($knownIds.ContainsKey($id)) { $knownIds.Remove($id); $duplicateIds[$id]=$true; continue }
        $tm=$def.SelectSingleNode('t:TestMethod',$ns)
        if ($null -eq $tm -or -not (Exact ($tm.GetAttribute('className')) $expectedClass) -or -not (Exact ($tm.GetAttribute('name')) $expectedMethod)) { $duplicateIds[$id]=$true; continue }
        $codeBase=$tm.GetAttribute('codeBase')
        $assemblyMatch=$false
        try {
            if ([IO.Path]::IsPathRooted($codeBase)) { $assemblyMatch=[StringComparer]::OrdinalIgnoreCase.Equals([IO.Path]::GetFullPath($codeBase),[IO.Path]::GetFullPath($AssemblyPath)) }
        } catch { $assemblyMatch=$false }
        if (-not $assemblyMatch) { $duplicateIds[$id]=$true; continue }
        $knownIds[$id]=$true
    }
    $usedExecutions=[System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($row in $rows) {
        $id=$row.GetAttribute('testId')
        $execution=$row.GetAttribute('executionId')
        $outcome=$row.GetAttribute('outcome')
        if (-not $knownIds.ContainsKey($id) -or $duplicateIds.ContainsKey($id) -or $execution -notmatch '\A[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}\z' -or -not $usedExecutions.Add($execution) -or $knownOutcomes -cnotcontains $outcome) {
            $observed.foreignOrUnrecognizedRows++
            continue
        }
        # A theory skip (single display or no tuple) and unknown adapter display format
        # remain diagnostic-only. Tuple values are included only when exactly recognized.
        $display=$row.GetAttribute('testName')
        $tuple=$null
        if ($ExpectedRows -eq 5 -and $display.StartsWith("$MethodFqn(",[StringComparison]::Ordinal)) {
            $suffix=$display.Substring($MethodFqn.Length+1)
            $m=[regex]::Match($suffix,'\Adecline:\s*(true|false),\s*expire:\s*(true|false),\s*atomic:\s*(true|false),\s*withService:\s*(true|false)\s*\)\z',[Text.RegularExpressions.RegexOptions]::IgnoreCase)
            if ($m.Success) {
                $candidate=-join @(1..4 | ForEach-Object { if ($m.Groups[$_].Value -ieq 'true') { 'T' } else { 'F' } })
                if ($candidate -cin @('FFFF','TFFF','TTFF','TFTF','FFTT')) { $tuple=$candidate }
            }
        }
        $observed.exactKnownMethodRows+=@([ordered]@{ method=$MethodFqn; testId=$id; executionId=$execution; outcome=$outcome; theoryTuple=$tuple })
    }
    if ($observed.exactKnownMethodRows.Count -eq $rows.Count -and $rows.Count -gt 0 -and $rows.Count -eq $ExpectedRows -and $observed.foreignOrUnrecognizedRows -eq 0) {
        $observed.identityCoverage='expected-row-count-and-method-metadata-only'
    } elseif ($observed.exactKnownMethodRows.Count -gt 0) { $observed.identityCoverage='partial' }
    return $observed
}

try {
    Require ($ManualApproved.IsPresent -and (EnvValue 'CIRCLECI') -eq 'true' -and $env:OS -eq 'Windows_NT') 'manual-circleci-windows-required'
    Require (($PSVersionTable.PSEdition -eq 'Desktop') -and $PSVersionTable.PSVersion.Major -eq 5) 'windows-powershell-5-required'
    Require ((Exact $ApprovedBranch $approvedBranchLiteral) -and (Exact (EnvValue 'CIRCLE_BRANCH') $ApprovedBranch)) 'branch-provenance'
    Require ($ApprovedCommit -cmatch '\A[a-f0-9]{40}\z' -and (Exact (EnvValue 'CIRCLE_SHA1') $ApprovedCommit)) 'commit-provenance'
    Require ($ApprovedSdk -cmatch '\A10\.0\.[0-9]{3}\z') 'sdk-pin-required'
    Require ($ApprovedImage -cmatch '\Awindows-server-2022-gui:[0-9]{4}\.[0-9]{2}\.[0-9]+\z') 'image-pin-required'
    Require ((Exact (EnvValue 'CIRCLE_PROJECT_ID') 'c51298f5-d5e9-4ee2-9d06-e065dc852c1e') -and (Exact (EnvValue 'PHASE13_ACTUAL_PROJECT_SLUG') 'circleci/PYnSYDSJTn6iK7pP2xZMUi/RLTBpY4b2kJAz4PbufYGDK')) 'project-provenance'
    Require ((Exact (EnvValue 'PHASE13_ACTUAL_INTEGRATION') 'github_app') -and (Exact (EnvValue 'PHASE13_ACTUAL_EVENT') 'api')) 'integration-event-provenance'
    Require ((Exact (EnvValue 'PHASE13_ACTUAL_REPO_OWNER') 'jozefrezai') -and (Exact (EnvValue 'PHASE13_ACTUAL_REPO_NAME') 'kafe2') -and (Exact (EnvValue 'PHASE13_ACTUAL_CONFIG_REPO') 'jozefrezai/kafe2')) 'repository-provenance'
    Require ((Exact (EnvValue 'PHASE13_ACTUAL_CHECKOUT_BRANCH') $ApprovedBranch) -and (Exact (EnvValue 'PHASE13_ACTUAL_CONFIG_REF') ('refs/heads/' + $ApprovedBranch)) -and (Exact (EnvValue 'PHASE13_ACTUAL_CONFIG_PATH') '.circleci/config.yml')) 'config-checkout-ref-provenance'
    Require ((Exact (EnvValue 'PHASE13_ACTUAL_CHECKOUT_SHA') $ApprovedCommit) -and (Exact (EnvValue 'PHASE13_ACTUAL_CONFIG_SHA') $ApprovedCommit)) 'config-checkout-sha-provenance'
    Require ((EnvValue 'CIRCLE_BUILD_NUM') -match '\A[0-9]+\z') 'build-identity-required'
    Require ((EnvValue 'CIRCLE_WORKFLOW_ID') -match '\A[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}\z') 'workflow-identity-required'
    # Metadata names only, never print values or dump inherited environment.
    $sensitive = @(Get-ChildItem Env: | Where-Object { $_.Name -match '\A(?:KAFE2_|MONSTER|SQLCONNSTR_|CUSTOMCONNSTR_|ConnectionStrings__|NormalPortal__|ASPNETCORE_ConnectionStrings__|NUGET_CREDENTIALPROVIDERS_PATH|NUGET_PLUGIN_PATHS|NuGetPackageSourceCredentials_|VSS_NUGET_EXTERNAL_FEED_ENDPOINTS|ARTIFACTS_CREDENTIALPROVIDER_FEED_ENDPOINTS|OPENAI_API_KEY|AZURE_OPENAI_API_KEY|OPENROUTER_API_KEY|FREESMS|FREE_SMS|KAVENEGAR|AWS_SECRET_ACCESS_KEY|PAYPAL_CLIENT_SECRET|STRIPE_SECRET|GATEWAY_|PAYMENT_|BANK_|SMS_|MSBUILD|MSBuildSDKsPath|DOTNET_STARTUP_HOOKS|DOTNET_ADDITIONAL_DEPS|DOTNET_SHARED_STORE)' })
    Require ($sensitive.Count -eq 0) 'preexisting-sensitive-configuration-denied'
    $repo = GitValue @('rev-parse','--show-toplevel')
    $repo = [IO.Path]::GetFullPath($repo)
    CheckNoRedirect $repo
    Require (Exact (GitValue @('-C',$repo,'rev-parse','HEAD')) $ApprovedCommit) 'git-head-mismatch'
    $origin = GitValue @('-C',$repo,'config','--get','remote.origin.url')
    Require ($origin -cmatch '\A(?:https://github\.com/jozefrezai/kafe2(?:\.git)?|git@github\.com:jozefrezai/kafe2(?:\.git)?)\z') 'git-origin-mismatch'
    $global:LASTEXITCODE=0
    $dirty = @(& git.exe -C $repo status --porcelain --untracked-files=all 2>$null)
    Require ($LASTEXITCODE -eq 0 -and $dirty.Count -eq 0) 'unclean-checkout'

    $safeStage='source-verification'
    $manifestPath=Join-Path $PSScriptRoot 'v60-source-manifest.json'
    Require (Exact (HashFile $manifestPath) $approvedManifestSha) 'manifest-file-hash'
    $manifest=Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
    Require ((Exact ([string]$manifest.archive_sha256) $approvedArchiveSha) -and (Exact ([string]$manifest.root_manifest_sha256) '38029807c544270ea788d4556055472bb28a42a856ddaf77e32ccb911fe43686')) 'manifest-archive-identity'
    CheckSource $repo $manifest $true
    $seedRoot=Join-Path $PSScriptRoot 'worker-seed'
    CheckNoRedirect $seedRoot
    $seedPins=[ordered]@{'Program.cs'='287e45fc89477f1a49bc757ed59db99e82d64a2e0c1443b6cf3a177636b168d0'; 'Kafe2.WorkerFixtureSeed.csproj'='3b47620f5b2da8dfe7573fb7caa83b6da4ed1e2a682b332db56f693b2f72b44e'}
    foreach ($n in $seedPins.Keys) {
        $p=Join-Path $seedRoot $n
        CheckNoRedirect $p
        Require (Exact (HashFile $p) $seedPins[$n]) 'worker-seed-source-hash'
    }
    $expectedTree=@($manifest.files | ForEach-Object {[string]$_.path})+@('.gitattributes','.circleci/config.yml','.circleci/phase13/Run-V60-OriginalWorker.REVIEW.ps1','.circleci/phase13/v60-source-manifest.json','.circleci/phase13/worker-seed/Program.cs','.circleci/phase13/worker-seed/Kafe2.WorkerFixtureSeed.csproj')
    $global:LASTEXITCODE=-1
    $tree=@(& git.exe -C $repo ls-tree -r --name-only HEAD 2>$null)
    Require ($LASTEXITCODE -eq 0 -and $tree.Count -eq 773 -and $expectedTree.Count -eq 773) 'worker-tree-count'
    foreach($p in $expectedTree){Require ($tree -ccontains $p) 'worker-tree-path'}
    # Work from only admitted source, not solution, project tools, package configs,
    # Directory.Build.* or publishing scripts from the repository.
    $tmp=[IO.Path]::GetTempPath()
    CheckNoRedirect ($tmp.TrimEnd('\'))
    $work=Join-Path $tmp ('kafe2-worker-'+[Guid]::NewGuid().ToString('N'))
    Require (-not (Test-Path -LiteralPath $work)) 'temp-exists'
    [void](New-Item -ItemType Directory -Path $work)
    $ancestor=[IO.DirectoryInfo]::new((Split-Path -Parent $work))
    while ($null -ne $ancestor) {
        CheckNoRedirect $ancestor.FullName
        foreach ($name in @('Directory.Build.props','Directory.Build.targets','Directory.Packages.props','global.json','NuGet.Config','nuget.config')) {
            Require (-not (Test-Path -LiteralPath (Join-Path $ancestor.FullName $name))) 'ambient-build-configuration-denied'
        }
        $ancestor=$ancestor.Parent
    }
    foreach ($entry in $manifest.files) {
        $relative=([string]$entry.path).Replace('/','\')
        $destination=Join-Path $work $relative
        [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination))
        Copy-Item -LiteralPath (Join-Path $repo $relative) -Destination $destination
    }
    CheckSource $work $manifest $true
    $seedWork=Join-Path $work 'tools\Kafe2.WorkerFixtureSeed'
    Require (-not (Test-Path -LiteralPath $seedWork)) 'worker-seed-work-exists'
    [void](New-Item -ItemType Directory -Path $seedWork)
    foreach ($n in $seedPins.Keys) {
        $p=Join-Path $seedWork $n
        Copy-Item -LiteralPath (Join-Path $seedRoot $n) -Destination $p
        CheckNoRedirect $p
        Require (Exact (HashFile $p) $seedPins[$n]) 'worker-seed-copy-hash'
    }

    # Outside the checkout, under the fresh owned temp work root. We never store artifacts
    # from this path or any checkout path; only the in-memory safe projection is emitted.
    $receiptDir=Join-Path $work 'generated-private-receipt'
    Require (-not (Test-Path -LiteralPath $receiptDir)) 'receipt-dir-exists'
    [void](New-Item -ItemType Directory -Path $receiptDir)
    CheckNoRedirect $receiptDir
    $toolLog=Join-Path $work 'private-logs'
    [void](New-Item -ItemType Directory -Path $toolLog)
    $ledger=[ordered]@{ scope='one original worker group, review-only independent runner'; provenance=[ordered]@{
        project='jozefrezai/kafe2'; branch=$ApprovedBranch; commit=$ApprovedCommit; requestedSdk=$ApprovedSdk;
        requestedImage=$ApprovedImage; imageRuntimeAttestation='not independently available; declared pinned CircleCI image';
        buildNumber=(EnvValue 'CIRCLE_BUILD_NUM'); workflowId=(EnvValue 'CIRCLE_WORKFLOW_ID');
        sourceCount=767; sourceArchiveSha256=$approvedArchiveSha; sourceManifestSha256=$approvedManifestSha; seedBundleSha256='ed5850e4d04bdd0112f86cc33de558c69c5380780b3fc0d0b38d20d01bdd8243'; seedSourceHashes=$seedPins
    }; startedUtc=[DateTimeOffset]::UtcNow.ToString('o'); status='HOLD';
       originalIncrement=0; expandedPassedRows=0; formalAcceptanceIncrement=0; workerOnly=$true; groups=@() }
    SaveLedger
    Set-Location -LiteralPath $work

    $safeStage='sdk-localdb-preflight'
    $dotnet=(Get-Command dotnet.exe -CommandType Application).Source
    # Pin a local SDK and restore without ambient package-feed configuration.
    ('{"sdk":{"version":"'+$ApprovedSdk+'","rollForward":"disable","allowPrerelease":false}}') | Set-Content -LiteralPath (Join-Path $work 'global.json') -Encoding ASCII
    $env:DOTNET_CLI_HOME=Join-Path $work 'dotnet-home'
    $env:NUGET_PACKAGES=Join-Path $work 'packages'
    $env:NUGET_HTTP_CACHE_PATH=Join-Path $work 'nuget-http'
    $env:DOTNET_NOLOGO='1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    $env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
    Require ((Native $dotnet @('--version') 'sdk-version') -eq 0) 'dotnet-sdk-unavailable'
    Require (Exact ((Get-Content -Raw -LiteralPath (Join-Path $toolLog 'sdk-version.log')).Trim()) $ApprovedSdk) 'runtime-sdk-mismatch'
    $ledger['provenance']['actualSdk']=$ApprovedSdk

    $sqlRoot=Join-Path $env:ProgramFiles 'Microsoft SQL Server'
    Require (Test-Path -LiteralPath $sqlRoot -PathType Container) 'localdb-installation-missing'
    $candidates=@(Get-ChildItem -LiteralPath $sqlRoot -Directory | Where-Object { $_.Name -match '\A[0-9]{2,3}\z' } | Sort-Object { [int]$_.Name } -Descending |
        ForEach-Object { Join-Path $_.FullName 'Tools\Binn\SqlLocalDB.exe' } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
    Require ($candidates.Count -ge 1) 'localdb-executable-missing'
    $localdb=$candidates[0]
    CheckNoRedirect $localdb
    $signature=Get-AuthenticodeSignature -LiteralPath $localdb
    Require ($signature.Status -eq 'Valid' -and $null -ne $signature.SignerCertificate -and $signature.SignerCertificate.Subject -match 'O=Microsoft Corporation(?:,|$)') 'localdb-signature-unverified'
    Require ((Native $localdb @('versions') 'localdb-versions') -eq 0) 'localdb-version-check-failed'
    Require ((Native $localdb @('info') 'localdb-instances') -eq 0) 'localdb-instance-check-failed'
    $instances=@(Get-Content -LiteralPath (Join-Path $toolLog 'localdb-instances.log') | ForEach-Object { $_.Trim() })
    if ($instances -cnotcontains 'MSSQLLocalDB') {
        Require ((Native $localdb @('create','MSSQLLocalDB') 'localdb-create-default') -eq 0) 'localdb-default-create-failed'
    }
    Require ((Native $localdb @('start','MSSQLLocalDB') 'localdb-start-default') -eq 0) 'localdb-start-failed'
    Add-Type -AssemblyName System.Data
    $master=FreshConnection 'master'
    $master.Open()
    $ledger['provenance']['localDbEngine']=(ConfirmLocal $master 'master')
    $ledger['provenance']['localDbExecutableSha256']=HashFile $localdb
    SaveLedger

    $safeStage='approved-dependency-restore'
    $nugetConfig=Join-Path $work 'NuGet.Config'
    @'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
  </packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
</configuration>
'@ | Set-Content -LiteralPath $nugetConfig -Encoding UTF8
    $testProject=Join-Path $work 'tests\Kafe2.UnitTests\Kafe2.UnitTests.csproj'
    $infraProject=Join-Path $work 'src\Kafe2.Infrastructure\Kafe2.Infrastructure.csproj'
    $seedProject=Join-Path $seedWork 'Kafe2.WorkerFixtureSeed.csproj'
    Require ((Native $dotnet @('restore',$seedProject,'--configfile',$nugetConfig,'--no-http-cache',('-p:RestoreConfigFile='+$nugetConfig)) 'restore-worker-seed') -eq 0) 'worker-seed-restore-failed'
    Require ((Native $dotnet @('build',$seedProject,'--configuration','Release','--no-restore') 'build-worker-seed') -eq 0) 'worker-seed-build-failed'
    Require ((Native $dotnet @('restore',$testProject,'--configfile',$nugetConfig,'--no-http-cache',('-p:RestoreConfigFile='+$nugetConfig)) 'restore-unit-project') -eq 0) 'test-restore-failed'
    Require ((Native $dotnet @('build',$testProject,'--configuration','Release','--no-restore') 'build-unit-project') -eq 0) 'test-build-failed'
    $assetHashes=[ordered]@{}
    foreach ($relativeAssets in @('tests/Kafe2.UnitTests/obj/project.assets.json','src/Kafe2.Infrastructure/obj/project.assets.json','src/Kafe2.Application/obj/project.assets.json','src/Kafe2.Domain/obj/project.assets.json')) {
        $assetHashes[$relativeAssets]=HashFile (Join-Path $work ($relativeAssets.Replace('/','\')))
    }
    $ledger['provenance']['actualAssetsSha256']=$assetHashes
    $assembly=Join-Path $work 'tests\Kafe2.UnitTests\bin\Release\net10.0\Kafe2.UnitTests.dll'
    $assemblySha=HashFile $assembly
    $ledger['provenance']['testAssemblySha256']=$assemblySha
    # Capture the build artifacts' project dependency identity in the private receipt.
    $infraDll=Join-Path $work 'src\Kafe2.Infrastructure\bin\Release\net10.0\Kafe2.Infrastructure.dll'
    $ledger['provenance']['infrastructureAssemblySha256']=HashFile $infraDll
    $seedDll=Join-Path $seedWork 'bin\Release\net10.0\Kafe2.WorkerFixtureSeed.dll'
    $seedSha=HashFile $seedDll
    $ledger['provenance']['seedAssemblySha256']=$seedSha
    $seedInfra=Join-Path $seedWork 'bin\Release\net10.0\Kafe2.Infrastructure.dll'
    Require (Exact (HashFile $seedInfra) $ledger.provenance.infrastructureAssemblySha256) 'seed-infrastructure-assembly-mismatch'
    $testInfra=Join-Path (Split-Path -Parent $assembly) 'Kafe2.Infrastructure.dll'
    Require (Exact (HashFile $testInfra) $ledger.provenance.infrastructureAssemblySha256) 'test-infrastructure-copy-mismatch-after-build'
    $ledger['provenance']['seedAssetsSha256']=HashFile (Join-Path $seedWork 'obj\project.assets.json')
    foreach ($n in $seedPins.Keys){Require (Exact (HashFile (Join-Path $seedWork $n)) $seedPins[$n]) 'worker-seed-source-changed'}
    $efPath=Join-Path $work 'ef-tool' 
    Require ((Native $dotnet @('tool','install','dotnet-ef','--version','10.0.16','--tool-path',$efPath,'--configfile',$nugetConfig,'--no-cache') 'restore-pinned-ef-tool') -eq 0) 'ef-tool-restore-failed'
    $ef=Join-Path $efPath 'dotnet-ef.exe'
    Require ((Native $ef @('--version') 'ef-version') -eq 0) 'ef-version-failed'
    Require ((Get-Content -Raw -LiteralPath (Join-Path $toolLog 'ef-version.log')) -match '(?m)^10\.0\.16\s*$') 'ef-version-mismatch'
    $ledger['provenance']['efVersion']='10.0.16'
    $ledger['provenance']['efToolShimSha256']=HashFile $ef
    # Build tools can write generated files; recheck all admitted source bytes, prohibiting
    # any source alteration. Build output is intentionally not part of the original manifest.
    CheckSource $work $manifest $false
    $coreMigrations=@(MigrationIds $manifest 'Persistence')
    $growthMigrations=@(MigrationIds $manifest 'Growth')
    $restaurantMigrations=@(MigrationIds $manifest 'RestaurantWeb')
    $groups=@([ordered]@{ id='05-worker'; method='Kafe2.UnitTests.OperationalModelRecoveryWorkerTests.HostedWorkerRecoversOnStartupAndStopsWithoutANetworkProvider'; rows=1 })
    foreach ($group in $groups) {
        $safeStage='fixture-'+$group.id
        Write-Host ('Starting controlled original group: '+$group.id)
        $entry=[ordered]@{ id=$group.id; method=$group.method; expectedRows=$group.rows; status='HOLD'; stage='fixture'; cleanup='not-started'; coreMigrations=@(); growthMigrations=@(); restaurantMigrations=@(); seedVerified=$false; trxSha256=$null; projection=$null; observedTrx=$null; testExitCode=$null }
        $ledger.groups+=@($entry)
        SaveLedger
        $catalog='Kafe2_Demo_'+[Guid]::NewGuid().ToString('N').Substring(0,12)
        $entry['catalog']=$catalog
        $claim=$null
        $mayContinue=$false
        $verifiedPassed=$false
        $stage='create'
        try {
            $claim=CreateOwnedCatalog $catalog
            $entry.cleanup='owned'
            CheckClaim $catalog $claim
            $stage='core-migrate'
            $conn=FreshConnection $catalog
            try {$localDesign=$conn.ConnectionString; $env:KAFE2_DESIGN_SQL=$localDesign} finally {$conn.Dispose()}
            try {
                Require (Exact (EnvValue 'KAFE2_DESIGN_SQL') $localDesign) 'explicit-local-design-required'
                Require ((Native $ef @('database','update','--configuration','Release','--no-build','--project',$infraProject,'--startup-project',$infraProject,'--context','KafeDbContext') ($group.id+'-core-migration')) -eq 0) 'core-migration-failed'
            } finally {[Environment]::SetEnvironmentVariable('KAFE2_DESIGN_SQL',$null,'Process')}
            CheckClaim $catalog $claim
            CheckMigrations $catalog 'Persistence' $coreMigrations
            $entry.coreMigrations=$coreMigrations
            $stage='growth-migrate'
            $env:KAFE2_V2_LOCALDB=$catalog
            try {
                Require (Exact (EnvValue 'KAFE2_V2_LOCALDB') $catalog) 'explicit-growth-local-required'
                Require ((Native $ef @('database','update','--configuration','Release','--no-build','--project',$infraProject,'--startup-project',$infraProject,'--context','KafeGrowthDbContext') ($group.id+'-growth-migration')) -eq 0) 'growth-migration-failed'
            } finally {[Environment]::SetEnvironmentVariable('KAFE2_V2_LOCALDB',$null,'Process')}
            CheckClaim $catalog $claim
            CheckMigrations $catalog 'Growth' $growthMigrations
            $entry.growthMigrations=$growthMigrations
            $stage='restaurant-migrate'
            $env:KAFE2_V3_WEB_LOCALDB=$catalog
            try {
                Require (Exact (EnvValue 'KAFE2_V3_WEB_LOCALDB') $catalog) 'explicit-v3-local-required'
                Require ((Native $ef @('database','update','--configuration','Release','--no-build','--project',$infraProject,'--startup-project',$infraProject,'--context','KafeRestaurantWebDbContext') ($group.id+'-restaurant-migration')) -eq 0) 'restaurant-migration-failed'
            } finally {[Environment]::SetEnvironmentVariable('KAFE2_V3_WEB_LOCALDB',$null,'Process')}
            CheckClaim $catalog $claim
            CheckMigrations $catalog 'RestaurantWeb' $restaurantMigrations
            $entry.restaurantMigrations=$restaurantMigrations
            $stage='seed'
            ClearFixtureEnv
            Require (@(Get-ChildItem Env:|Where-Object {$_.Name -match '\A(?:KAFE2_|ConnectionStrings__|ASPNETCORE_ConnectionStrings__|SQLCONNSTR_|CUSTOMCONNSTR_)'}).Count -eq 0) 'seed-environment-not-clear'
            foreach ($n in $seedPins.Keys){Require (Exact (HashFile (Join-Path $seedWork $n)) $seedPins[$n]) 'worker-seed-source-changed'}
            Require (Exact (HashFile $seedDll) $seedSha) 'worker-seed-assembly-changed'
            Require (Exact (HashFile $seedInfra) $ledger.provenance.infrastructureAssemblySha256) 'worker-seed-infrastructure-changed'
            $id=$claim.Id.ToString([Globalization.CultureInfo]::InvariantCulture)
            $ticks=$claim.Created.Ticks.ToString([Globalization.CultureInfo]::InvariantCulture)
            Require ((Native $dotnet @($seedDll,'--seed-only','--manual-approved',$catalog,$id,$ticks) 'worker-seed-run') -eq 0) 'worker-seed-nonzero'
            $seedLog=Join-Path $toolLog 'worker-seed-run.log'
            CheckNoRedirect $seedLog
            Require ((Get-Item -LiteralPath $seedLog).Length -lt 1024) 'worker-seed-receipt-size'
            Require (Exact ((Get-Content -Raw -LiteralPath $seedLog).Trim()) 'SYNTHETIC_DEMO_SEED_ONLY=1; APPROVED_BRANCHES=2; MODEL_POLICIES=0; MODEL_LEASES=0; TESTS_RUN=0') 'worker-seed-receipt-mismatch'
            CheckSeedReceipt $catalog $claim
            foreach ($n in $seedPins.Keys){Require (Exact (HashFile (Join-Path $seedWork $n)) $seedPins[$n]) 'worker-seed-source-changed-after-seed'}
            Require (Exact (HashFile $seedDll) $seedSha) 'worker-seed-assembly-changed-after-seed'
            Require (Exact (HashFile $seedInfra) $ledger.provenance.infrastructureAssemblySha256) 'worker-seed-infrastructure-changed-after-seed'
            $entry.seedVerified=$true
            Require (Exact (HashFile $assembly) $assemblySha) 'assembly-changed-before-run'
            Require (Exact (HashFile $infraDll) $ledger.provenance.infrastructureAssemblySha256) 'infrastructure-changed-before-run'
            Require (Exact (HashFile $testInfra) $ledger.provenance.infrastructureAssemblySha256) 'test-infrastructure-copy-mismatch-before-run'
            $env:KAFE2_OPERATIONAL_LEDGER_DB=$catalog
            $env:KAFE2_V3_WEB_LOCALDB=$catalog
            Require ((Exact (EnvValue 'KAFE2_OPERATIONAL_LEDGER_DB') $catalog) -and (Exact (EnvValue 'KAFE2_V3_WEB_LOCALDB') $catalog)) 'worker-test-local-pair'
            $stage='test'
            $resultPath=Join-Path $work ('raw-'+$group.id)
            Require (-not (Test-Path -LiteralPath $resultPath)) 'result-dir-exists'
            [void](New-Item -ItemType Directory -Path $resultPath)
            $entry.testExitCode=Native $dotnet @('test',$testProject,'--configuration','Release','--no-build','--no-restore','--filter',('FullyQualifiedName='+$group.method),'--results-directory',$resultPath,'--logger','trx;LogFileName=exact.trx') ($group.id+'-test')
            $trx=Join-Path $resultPath 'exact.trx'
            if (Test-Path -LiteralPath $trx -PathType Leaf) {
                CheckNoRedirect $trx
                Require ((Get-Item -LiteralPath $trx).Length -gt 0 -and (Get-Item -LiteralPath $trx).Length -lt 4000000) 'trx-size-denied'
                $entry.trxSha256=HashFile $trx
                try { $entry.observedTrx=ReadObservedTrx $trx $group.method $assembly $group.rows }
                catch { $entry.observedTrx=[ordered]@{ diagnosticOnly=$true; expectedMethod=$group.method; expectedRows=$group.rows; status='unreadable-or-unrecognized' } }
            }
            Require ($entry.testExitCode -eq 0) 'nonzero-test-exit'
            $stage='trx'
            $entry.projection=ReadStrictTrx $trx $group.method $assembly $group.rows
            Require (Exact (HashFile $assembly) $assemblySha) 'assembly-changed-after-run'
            Require (Exact (HashFile $infraDll) $ledger.provenance.infrastructureAssemblySha256) 'infrastructure-changed-after-run'
            Require (Exact (HashFile $testInfra) $ledger.provenance.infrastructureAssemblySha256) 'test-infrastructure-copy-mismatch-after-run'
            CheckSource $work $manifest $false
            $verifiedPassed=$true
        } catch {
            # Do not log arbitrary exception text/stdout/test output, which could
            # contain paths or credentials. Stage/exit/strict projection are retained.
            $entry.stage=$stage
            $entry.status='HOLD-or-failed'
        } finally {
            ClearFixtureEnv
            if ($null -ne $claim) {
                try {
                    DropOwnedCatalog $catalog $claim
                    $entry.cleanup='verified-absent'
                    $mayContinue=$true
                } catch {
                    $entry.cleanup='failed-or-unverified'
                }
            } else {
                # Creation may have returned an uncertain failure. No ownership proof:
                # do not drop; abort remaining work and let the isolated VM expire.
                $entry.cleanup='unowned-or-not-created; VM discard only'
            }
            if ($verifiedPassed -and $mayContinue) {
                $entry.stage='complete'
                $entry.status='Passed'
                $ledger.originalIncrement=[int]$ledger.originalIncrement+1
                $ledger.expandedPassedRows=[int]$ledger.expandedPassedRows+[int]$group.rows
            } elseif ($verifiedPassed) { $entry.status='HOLD-cleanup' }
            SaveLedger
        }
        Write-Host ('Group '+$group.id+' '+$entry.status+'; cleanup '+$entry.cleanup)
        if (-not $mayContinue) { throw 'cleanup-or-ownership-blocked' }
    }
    Require ($ledger.originalIncrement -le 1 -and $ledger.expandedPassedRows -le 1) 'receipt-count-invariant'
    if ($ledger.originalIncrement -eq 1 -and $ledger.expandedPassedRows -eq 1) {
        $ledger.status='one-independent-original-worker-group-pass; formal acceptance HOLD'
        $overall=0
    } else {
        $ledger.status='worker-original-group-HOLD-or-failed'
    }
    $ledger['completedUtc']=[DateTimeOffset]::UtcNow.ToString('o')
    SaveLedger
} catch {
    $overall=1
    if ($null -ne $ledger) {
        $ledger.status='HOLD-before-completion'
        $ledger['blockedStage']=$safeStage
        $ledger['completedUtc']=[DateTimeOffset]::UtcNow.ToString('o')
        SaveLedger
    }
    Write-Host ('HOLD at admitted stage: '+$safeStage)
} finally {
    # Never delete any path/candidate checkout. Ephemeral VM owns all temporary logs
    # and files. No raw logs/TRX/DB/source copies are published by this runner.
    if ($null -ne $ledger) { ClearFixtureEnv }
    if ($null -ne $master) { $master.Dispose() }
    if ($null -ne $ledger) {
        # Deliberately no read-back: never relay a preexisting or arbitrary disk file.
        # Run only after the CircleCI project and logs have been independently verified private.
        Write-Host 'BEGIN_KAFE2_GENERATED_SANITIZED_RECEIPT'
        Write-Host ($ledger | ConvertTo-Json -Depth 20 -Compress)
        Write-Host 'END_KAFE2_GENERATED_SANITIZED_RECEIPT'
    }
}
exit $overall
