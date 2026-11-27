[CmdletBinding()]
param(
    [string]$CustomAiDir = "C:\Program Files (x86)\Steam\steamapps\common\Automobilista 2\UserData\CustomAIDrivers",
    [string]$DatPath = "",
    [switch]$SyncToRaceMgr,
    [string]$RaceMgrDatPath = "E:\github\race_mgr\src\main\resources\AgyAMS2RealNames.dat"
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($DatPath)) {
    $DatPath = Join-Path (Split-Path $PSScriptRoot -Parent) "data\AgyAMS2RealNames.dat"
}
if (-not (Test-Path $DatPath)) {
    throw "Existing AgyAMS2RealNames.dat not found at $DatPath"
}
if (-not (Test-Path $CustomAiDir)) {
    throw "CustomAIDrivers directory not found at $CustomAiDir"
}

$existingLines = Get-Content $DatPath -Encoding UTF8

# Preserve L (generic ranks), D (direct Reiza->real mappings), and M (model rosters) verbatim.
$lLines = New-Object System.Collections.Generic.List[string]
$dLines = New-Object System.Collections.Generic.List[string]
$mLines = New-Object System.Collections.Generic.List[string]
$preservedR = New-Object System.Collections.Generic.List[string]
$preservedC = New-Object System.Collections.Generic.List[string]
$preservedQ = New-Object System.Collections.Generic.List[string]
$preservedT = New-Object System.Collections.Generic.List[string]

$xmlFiles = Get-ChildItem (Join-Path $CustomAiDir "*.xml") | Sort-Object BaseName
$xmlClasses = New-Object System.Collections.Generic.HashSet[string]([StringComparer]::OrdinalIgnoreCase)
foreach ($f in $xmlFiles) {
    [void]$xmlClasses.Add($f.BaseName)
}

foreach ($line in $existingLines) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $parts = $line.Split("`t")
    $prefix = $parts[0]
    switch ($prefix) {
        "L" { $lLines.Add($line) }
        "D" { $dLines.Add($line) }
        "M" { $mLines.Add($line) }
        "R" {
            if ($parts.Length -ge 2 -and -not $xmlClasses.Contains($parts[1])) {
                $preservedR.Add($line)
            }
        }
        "C" {
            $cls = if ($parts.Length -ge 2 -and $parts[1] -match '^([^:]+):') { $Matches[1] } else { "" }
            if ($cls -eq "ANY" -or -not $xmlClasses.Contains($cls)) {
                $preservedC.Add($line)
            }
        }
        "Q" {
            if ($parts.Length -ge 2 -and -not $xmlClasses.Contains($parts[1])) {
                $preservedQ.Add($line)
            }
        }
        "T" {
            if ($parts.Length -ge 2 -and -not $xmlClasses.Contains($parts[1])) {
                $preservedT.Add($line)
            }
        }
    }
}

$newR = New-Object System.Collections.Generic.List[string]
$newC = New-Object System.Collections.Generic.List[string]
$newQ = New-Object System.Collections.Generic.List[string]
$newT = New-Object System.Collections.Generic.List[string]

$seenR = New-Object System.Collections.Generic.HashSet[string]([StringComparer]::OrdinalIgnoreCase)
$seenC = New-Object System.Collections.Generic.HashSet[string]([StringComparer]::OrdinalIgnoreCase)
$seenQ = New-Object System.Collections.Generic.HashSet[string]([StringComparer]::OrdinalIgnoreCase)
$seenT = New-Object System.Collections.Generic.HashSet[string]([StringComparer]::OrdinalIgnoreCase)

foreach ($f in $xmlFiles) {
    $cls = $f.BaseName
    $raw = Get-Content $f.FullName -Raw -Encoding UTF8
    $cleanXml = [regex]::Replace($raw, '<!--[\s\S]*?-->', '').TrimStart()
    if ([string]::IsNullOrWhiteSpace($cleanXml)) { continue }

    try {
        [xml]$doc = $cleanXml
    } catch {
        Write-Warning "Skipping invalid XML $($f.Name): $_"
        continue
    }

    $drivers = $doc.SelectNodes("//driver")
    if (-not $drivers) { continue }

    $liveryToName = @{}

    # First pass: base driver entries (no tracks attribute)
    foreach ($d in $drivers) {
        $tracksAttr = $d.GetAttribute("tracks")
        if (-not [string]::IsNullOrWhiteSpace($tracksAttr)) { continue }

        $liv = $d.GetAttribute("livery_name")
        $nameNode = $d.SelectSingleNode("name")
        $nm = if ($nameNode) { $nameNode.InnerText.Trim() } else { "" }
        if ($liv -and $nm -and -not $liveryToName.ContainsKey($liv)) {
            $liveryToName[$liv] = $nm
        }
        if (-not $nm) { continue }

        $rNode = $d.SelectSingleNode("race_skill")
        $qNode = $d.SelectSingleNode("qualifying_skill")
        $rs = if ($rNode -and -not [string]::IsNullOrWhiteSpace($rNode.InnerText)) { $rNode.InnerText.Trim() } else { "0.85" }
        $qs = if ($qNode -and -not [string]::IsNullOrWhiteSpace($qNode.InnerText)) { $qNode.InnerText.Trim() } else { "" }

        $carNo = ""
        if ($liv -match '#(\d+)') {
            $carNo = $Matches[1]
        }

        $rk = "$cls|$nm"
        if ($seenR.Add($rk)) {
            $newR.Add("R`t$cls`t$nm`t$carNo`t$rs")
        }

        if ($carNo) {
            $ck = "$cls`:$nm"
            if ($seenC.Add($ck)) {
                $newC.Add("C`t$ck`t$carNo")
            }
        }

        if ($qs) {
            $qk = "$cls|$nm"
            if ($seenQ.Add($qk)) {
                $newQ.Add("Q`t$cls`t$nm`t$qs")
            }
        }
    }

    # Second pass: track-specific skill overrides
    foreach ($d in $drivers) {
        $tracksAttr = $d.GetAttribute("tracks")
        if ([string]::IsNullOrWhiteSpace($tracksAttr)) { continue }

        $liv = $d.GetAttribute("livery_name")
        $nameNode = $d.SelectSingleNode("name")
        $nm = if ($nameNode) { $nameNode.InnerText.Trim() } else { "" }
        if (-not $nm -and $liv -and $liveryToName.ContainsKey($liv)) {
            $nm = $liveryToName[$liv]
        }
        if (-not $nm) { continue }

        $rNode = $d.SelectSingleNode("race_skill")
        $qNode = $d.SelectSingleNode("qualifying_skill")
        $rs = if ($rNode) { $rNode.InnerText.Trim() } else { "" }
        $qs = if ($qNode) { $qNode.InnerText.Trim() } else { "" }
        if (-not $rs -and -not $qs) { continue }

        $tracks = $tracksAttr.Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne "" }
        foreach ($tr in $tracks) {
            $tk = "$cls|$tr|$nm"
            if ($seenT.Add($tk)) {
                $newT.Add("T`t$cls`t$tr`t$nm`t$rs`t$qs")
            }
        }
    }
}

$allLines = New-Object System.Collections.Generic.List[string]
$allLines.AddRange($lLines)
$allLines.AddRange($dLines)
$allLines.AddRange($mLines)
$allLines.AddRange($preservedR)
$allLines.AddRange($newR)
$allLines.AddRange($preservedC)
$allLines.AddRange($newC)
$allLines.AddRange($preservedQ)
$allLines.AddRange($newQ)
$allLines.AddRange($preservedT)
$allLines.AddRange($newT)

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllLines($DatPath, $allLines, $utf8NoBom)

Write-Host "Updated $DatPath"
Write-Host ("  L={0} D={1} M={2} R={3} C={4} Q={5} T={6} (from {7} XML files)" -f `
    $lLines.Count, $dLines.Count, $mLines.Count, ($preservedR.Count + $newR.Count), `
    ($preservedC.Count + $newC.Count), ($preservedQ.Count + $newQ.Count), `
    ($preservedT.Count + $newT.Count), $xmlFiles.Count)

if ($SyncToRaceMgr) {
    Copy-Item $DatPath $RaceMgrDatPath -Force
    Write-Host "Synced to $RaceMgrDatPath"
}
