param([string]$Base='http://127.0.0.1:5200')
$ErrorActionPreference='Stop'
if($Base -ne 'http://127.0.0.1:5200'){throw 'Only the dedicated loopback acceptance server is allowed.'}
function Check($condition,[string]$What){if(!$condition){throw $What}}
function Call([string]$Method,[string]$Path,[int]$Status){
    $r=Invoke-WebRequest -Method $Method -Uri "$Base$Path" -SkipHttpErrorCheck -TimeoutSec 10
    Check ($r.StatusCode -eq $Status) "$Method $Path returned $($r.StatusCode), expected $Status"
    if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$json=if($r.Content -is [byte[]]){[Text.Encoding]::UTF8.GetString($r.Content)}else{[string]$r.Content};return ($json|ConvertFrom-Json)}
    return $null
}
$p='/api/v1'
$c=Call GET "$p/cities" 200
Check (@($c.items).Count -gt 0) 'No fixtures in cities.'
$city=$c.items[0].id
$s=Call GET "$p/search?cityId=$city&sort=discount&limit=2" 200
Check (@($s.items).Count -eq 2) 'Expected two published demo offers.'
Check ($s.items[0].discountBasisPoints -ge $s.items[1].discountBasisPoints) 'Offer order is incorrect.'
$cf=Call GET "$p/cafes?cityId=$city" 200
Check (@($cf.items).Count -eq 2 -and @($cf.items|Where-Object venueType -ne 'cafe').Count -eq 0) 'Cafe category invalid.'
$rr=Call GET "$p/restaurants?cityId=$city" 200
Check (@($rr.items).Count -eq 0) 'No fixture restaurant should be returned.'
$forbid=Call GET "$p/cafes?cityId=$city&venueType=restaurant" 400
Check ($forbid.code -eq 'invalid_request') 'Return problem code for an invalid category.'
$near=Call GET "$p/search?cityId=$city&lat=28.968&lon=50.84&sort=near" 200
Check ($null -ne $near.items[0].distanceKilometers) 'Distance missing.'
$duplicate=Call GET "$p/search?cityId=$city&limit=1&limit=2" 400
Check ($duplicate.code -eq 'invalid_request') 'Repeated field should be rejected.'
$invalid=Call GET "$p/search?cityId=$city&sort=near&lat=28" 400
Check ($invalid.code -eq 'invalid_request') 'Coordinate pair should be required.'
$branch=$s.items[0].branchId
$offer=$s.items[0].offerId
$d=Call GET "$p/branches/$branch" 200
Check ($d.id -eq $branch -and $d.cityId -eq $city) 'Branch is not in this city.'
$branchKeys=($d.PSObject.Properties.Name|Sort-Object)-join ','
Check ($branchKeys -eq 'address,cityId,id,latitude,longitude,name,venueType') 'Public branch leaked fields.'
$m=Call GET "$p/branches/$branch/menu" 200
Check (@($m.items).Count -gt 0 -and $m.items[0].priceRial -is [ValueType]) 'Menu or price invalid.'
Check ($null -eq $m.items[0].PSObject.Properties['stockOnHand']) 'Private stock count leaked.'
$badBranch=Call GET "$p/branches/$([guid]::NewGuid())" 404
Check ($badBranch.code -eq 'not_found') 'Missing branch returned wrong code.'
$badId=Call GET "$p/branches/not-a-guid" 400
Check ($badId.code -eq 'invalid_request') 'Malformed branch returned wrong code.'
$day=Call GET "$p/branches/$branch/availability?offerId=$offer&date=2026-12-14&party=2" 200
Check ($day.localDate -eq '2026-12-14' -and @($day.slots).Count -gt 0) 'Fixture capacity missing.'
Check ($null -eq $day.slots[0].PSObject.Properties['seatId']) 'Private seat id leaked.'
$badOffer=Call GET "$p/branches/$branch/availability?offerId=$([guid]::NewGuid())&date=2026-12-14" 404
Check ($badOffer.code -eq 'not_found') 'Wrong offer was not rejected.'
$map=Call GET "$p/maps" 200
Check ($map.routeMode -eq 'walking' -and $map.streetDataUrl -eq '/maps/bushehr-streets.json') 'Wrong capabilities.'
[void](Call GET "$p/me" 404);[void](Call POST "$p/payments" 404);[void](Call POST "$p/auth/messenger/telegram/exchange" 404)
$raw=Invoke-WebRequest -Uri "$Base$p/cities" -TimeoutSec 5
Check ($raw.Headers.'Cache-Control' -match 'no-store') 'Versioned data must not be cached.'
$old=Invoke-WebRequest 'http://127.0.0.1:5192/' -TimeoutSec 5
Check ($old.StatusCode -eq 200) 'The running user preview must remain accessible.'
'PASS: all eight implemented v1 operations, contract errors, allowlisted public fields, disabled planned identity and payment, no-store, original preview still live.'
