[CmdletBinding()]
param([switch]$GrowthOff)
$ErrorActionPreference='Stop'
$root=(Split-Path -Parent $PSScriptRoot)
$base='http://127.0.0.1:5202'
$customer='/api/discovery/preview'
$staff='/api/discovery/ops'
function Need($condition,$text){if(!$condition){throw $text}}
function Api($method,$path,$session,$status,$body,$origin=$base){
    $p=@{Uri=$base+$path;Method=$method;Headers=@{Origin=$origin};WebSession=$session;SkipHttpErrorCheck=$true;TimeoutSec=10}
    if($null -ne $body){$p.ContentType='application/json';$p.Body=$body|ConvertTo-Json -Compress -Depth 6}
    $r=Invoke-WebRequest @p
    Need ($r.StatusCode -eq $status) "$method $path expected $status, received $($r.StatusCode)"
    if($r.Content -and $r.Headers.'Content-Type' -match 'json'){
        $json=if($r.Content -is [byte[]]){[Text.Encoding]::UTF8.GetString($r.Content)}else{[string]$r.Content}
        return $json|ConvertFrom-Json
    }
    return $null
}
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$manager=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$owner=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$marketer=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$one=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$two=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$nullptr=$null
$missing=if($GrowthOff){404}else{401}
Api GET "$customer/growth-v2" $anon $missing $nullptr|Out-Null
Api GET "$staff/growth-v2" $anon $missing $nullptr|Out-Null
$api=Invoke-WebRequest -Uri "$base/api/v1/cities" -SkipHttpErrorCheck -TimeoutSec 7
Need ($api.StatusCode -eq 200) 'Read-only existing V1 cities route changed'
foreach($role in @(@('manager',$manager),@('owner',$owner),@('marketer',$marketer))){
    Api POST "$staff/signin" $role[1] 403 @{role=$role[0]} 'http://invalid.local'|Out-Null
    Api POST "$staff/signin" $role[1] 200 @{role=$role[0]}|Out-Null
    $v1=Api GET "$staff/dashboard" $role[1] 200 $nullptr
    Need ($v1.role -ieq $role[0]) 'V1 signed-in role changed'
    if($role[0] -eq 'owner'){
        $branch=$null
        foreach($candidate in $v1.branches){
            $public=Invoke-WebRequest -Uri "$base/api/v1/branches/$($candidate.id)" -TimeoutSec 7 -SkipHttpErrorCheck
            if($public.StatusCode -eq 200){$branch=$candidate.id;break}
        }
        Need ($null -ne $branch) 'No publicly approved synthetic branch in owner fixture'
        Api GET "$customer/growth-v2/venue/00000000-0000-0000-0000-000000000001" $anon 404 $nullptr|Out-Null
        if($GrowthOff){Api GET "$customer/growth-v2/venue/$branch" $anon 404 $nullptr|Out-Null}
        else {
            $venue=Api GET "$customer/growth-v2/venue/$branch" $anon 200 $nullptr
            Need ($venue.branch.id -eq $branch -and $venue.requiresExplicitConsent) 'Wrong branch or missing consent protection'
            Need ($null -eq $venue.services -and !$venue.media.Count -and $null -eq $venue.profile) 'Disabled sections exposed'
            Need ($null -eq $venue.branch.PSObject.Properties['ownerId']) 'Venue response exposed internal identity'
        }
    }

    Api GET "$customer/growth-v2" $role[1] $missing $nullptr|Out-Null
    if(!$GrowthOff){
        $me=Api GET "$staff/growth-v2" $role[1] 200 $nullptr
        Need ($me.role -ieq $role[0] -and $me.preview) 'V2 signed-in staff role changed'
        if($role[0] -eq 'marketer'){
            Need ($me.payout -eq 'Unverified' -and !$me.active) 'Default-disabled marketer rewards exposed or false payout'
            Need ($null -eq $me.PSObject.Properties['report']) 'Marketer got a manager-only report'
        }else{
            Need (!$me.servicesOn -and $null -eq $me.services) 'Default-disabled optional services exposed'
            $start='2026-12-14T00%3A00%3A00Z'
            Api GET "$staff/growth-v2?from=$start&until=$start" $role[1] 400 $nullptr|Out-Null
        }
    }
}
foreach($entry in @(@(1,$one),@(2,$two))){
    $challenge=Api POST "$customer/challenge" $entry[1] 200 @{account=$entry[0]}
    Api POST "$customer/signin" $entry[1] 200 @{challenge=$challenge.challenge;code=$challenge.sampleCode;account=$entry[0]}|Out-Null
    $v1=Api GET "$customer/session" $entry[1] 200 $nullptr
    Need $v1.signedIn 'V1 customer session no longer works'
    Api GET "$staff/growth-v2" $entry[1] $missing $nullptr|Out-Null
    if(!$GrowthOff){
        $result=Api GET "$customer/growth-v2" $entry[1] 200 $nullptr
        Need ($result.preview -and !$result.features.notices -and !$result.features.birthday -and $null -eq $result.consent) 'Default consent flags fail'
        Need ($null -eq $result.PSObject.Properties['customerId']) 'Response exposed central private identity'
    }
    Api POST "$customer/logout" $entry[1] 200 @{}|Out-Null
    Api GET "$customer/growth-v2" $entry[1] $missing $nullptr|Out-Null
}
"PASS synthetic customer/staff cookies isolated; foreign origin denied; sign-out works; V1 active; venue approval and optional-service default respected; GrowthOff=$($GrowthOff.IsPresent)"

