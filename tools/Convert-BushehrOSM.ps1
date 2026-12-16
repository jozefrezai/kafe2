param([string]$InputFile='artifacts/map-source/bushehr.osm',[string]$OutputFile='src/Kafe2.Web/wwwroot/maps/bushehr-streets.json')
$ErrorActionPreference='Stop'
$root=(Get-Location).Path
$readerSettings=[Xml.XmlReaderSettings]::new()
$readerSettings.DtdProcessing=[Xml.DtdProcessing]::Prohibit
$r=[Xml.XmlReader]::Create((Resolve-Path $InputFile).Path,$readerSettings)
$xml=[Xml.XmlDocument]::new();try{$xml.Load($r)}finally{$r.Dispose()}
if($xml.DocumentElement.Name -ne 'osm'){throw 'Not OSM XML'}
$coord=[Collections.Generic.Dictionary[string,object]]::new()
$idx=[Collections.Generic.Dictionary[string,int]]::new()
$n=[Collections.Generic.List[object]]::new()
$e=[Collections.Generic.List[object]]::new()
$major=[Collections.Generic.List[object]]::new()
$minor=[Collections.Generic.List[object]]::new()
function Tags($element){$t=@{};foreach($p in $element.SelectNodes('tag')){$t[$p.GetAttribute('k')]=$p.GetAttribute('v')};return $t}
function AddNode($id){
    if(!$coord.ContainsKey($id)){return -1}
    if(!$idx.ContainsKey($id)){$idx[$id]=$n.Count;$n.Add($coord[$id].data)}
    return $idx[$id]
}
$allowed=@('residential','living_street','unclassified','primary','primary_link','secondary','secondary_link','tertiary','tertiary_link','service','track','footway','pedestrian','path','steps','sidewalk','cycleway')
$vehicle=@('residential','living_street','unclassified','primary','primary_link','secondary','secondary_link','tertiary','tertiary_link','service','track')
foreach($v in $xml.SelectNodes('/osm/node')){
    $lat=[double]$v.GetAttribute('lat');$lng=[double]$v.GetAttribute('lon')
    if($lat -lt 28.898 -or $lat -gt 28.990 -or $lng -lt 50.816 -or $lng -gt 50.859){continue}
    $t=Tags $v
    $coord[$v.GetAttribute('id')]=@{ data=@([int][math]::Round($lat*1e6),[int][math]::Round($lng*1e6)); footDenied=($t.foot -in ('no','private') -or ($t.barrier -in ('gate','fence','wall','lift_gate') -and $t.foot -notin ('yes','designated','permissive') -and $t.access -notin ('yes','permissive'))); carDenied=($t.motor_vehicle -in ('no','private') -or ($t.barrier -in ('bollard','block','gate','lift_gate','cycle_barrier') -and $t.motor_vehicle -notin ('yes','designated','permissive'))) }
}
foreach($w in $xml.SelectNodes('/osm/way')){
    $t=Tags $w
    if($t.highway -notin $allowed -or $t.highway -eq 'construction' -or $t.area -eq 'yes'){continue}
    $prev=-1;$prevId=$null
    $segment=[Collections.Generic.List[int]]::new()
    $drive=($t.highway -in $vehicle -and $t.motor_vehicle -notin ('no','private','customers') -and $t.vehicle -notin ('no','private') -and $t.access -notin ('no','private','customers','delivery','destination'))
    $walk=($t.foot -notin ('no','private','customers') -and ($t.access -notin ('no','private','customers','military') -or $t.foot -in ('yes','designated','permissive')))
    if(!$drive -and !$walk){continue}
    foreach($d in $w.SelectNodes('nd')){
        $id=$d.GetAttribute('ref');$k=AddNode $id
        if($k -lt 0){if($segment.Count -gt 1){if($t.highway -match '^primary|^secondary|^tertiary'){$major.Add($segment.ToArray())}else{$minor.Add($segment.ToArray())}};$segment.Clear();$prev=-1;continue}
        $segment.Add($k)
        if($prev -ge 0 -and $prev -ne $k){
            $cf=0;$cr=0
            if($walk -and !$coord[$prevId].footDenied -and !$coord[$id].footDenied){if($t.'oneway:foot' -ne '-1'){$cf=$cf -bor 1};if($t.'oneway:foot' -notin ('yes','1','true')){$cr=$cr -bor 1}}
            if($drive -and !$coord[$prevId].carDenied -and !$coord[$id].carDenied){
                if($t.oneway -ne '-1'){$cf=$cf -bor 2}
                if($t.oneway -notin ('yes','1','true') -and ($t.junction -ne 'roundabout' -or $t.oneway -eq 'no')){$cr=$cr -bor 2}
            }
            if($cf -or $cr){$e.Add(@($prev,$k,$cf,$cr))}
        }
        $prev=$k;$prevId=$id
    }
    if($segment.Count -gt 1){if($t.highway -match '^primary|^secondary|^tertiary'){$major.Add($segment.ToArray())}else{$minor.Add($segment.ToArray())}}
}
if($n.Count -lt 1000 -or $e.Count -lt 1000){throw 'Insufficient graph'}
$path=Join-Path $root $OutputFile
$parent=Split-Path -Parent $path;New-Item -ItemType Directory -Force $parent | Out-Null
$obj=@{version=1; source='OpenStreetMap contributors; ODbL 1.0'; fetched='2026-12-14'; bounds=@(28.901,50.818,28.988,50.857); nodes=$n; edges=$e; major=$major; minor=$minor}
[IO.File]::WriteAllText($path,(ConvertTo-Json -InputObject $obj -Depth 7 -Compress),[Text.UTF8Encoding]::new($false))
"nodes=$($n.Count) edges=$($e.Count) major=$($major.Count) minor=$($minor.Count) bytes=$((Get-Item $path).Length)"