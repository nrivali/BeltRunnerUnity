# Vega, the ship's onboard assistant: records the tutorial lines into Assets/Resources/Sfx/tut_<id>.mp3 with ElevenLabs.
# The lines must match Tutorial.cs word for word (the card shows the same text). The API key is read from the sibling
# BeltRunner repo's git-ignored elevenlabs.key and never written anywhere. Run from the repo root:
#   powershell -ExecutionPolicy Bypass -File tools/gen-voice.ps1            (skips lines whose mp3 exists)
#   powershell -ExecutionPolicy Bypass -File tools/gen-voice.ps1 -Force     (re-records everything)
param([string[]]$Only=@(), [switch]$Force)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$key=(Get-Content (Join-Path (Split-Path -Parent $root) 'BeltRunner\elevenlabs.key') -Raw).Trim()
$out=Join-Path $root 'Assets\Resources\Sfx'
$VOICE='WtA85syCrJwasGeHGH2p'   # the voice of Vega (the user's pick, 2026-09-15): energetic, approachable, friendly
$lines=[ordered]@{
  hello  = "Vega here, your ship's computer. Press Enter and we're off."
  fly    = "Steer with the mouse. W speeds up, S slows down. Fly to the marked copper rock."
  drill  = "Aim at the rock and hold the left mouse button. The glowing seam cuts fastest, and the ore flies to you."
  home   = "Good haul. Follow the CARGO SHIP marker and press H when you're close. I'll dock us."
  warp   = "Ore only sells at the Hub. Press H again and the cargo ship takes us there."
  sell   = "Welcome to the Hub. Press Sell all to turn that ore into credits."
  refit  = "Now open Ship upgrades and buy one. A bigger fuel tank or cargo hold is a good start."
  loop   = "That's the loop: mine, sell, upgrade. Save 250,000 credits and a jump drive takes us out of here."
}
$chars=0
foreach ($id in $lines.Keys){
  if ($Only.Count -gt 0 -and $Only -notcontains $id) { continue }
  $file=Join-Path $out ("tut_$id.mp3")
  if ((Test-Path $file) -and -not $Force) { "skip  tut_$id (exists)"; continue }
  # v3 ignores speed and break tags: pacing comes from the sentence ends. The audio tag sets the delivery (energetic,
  # approachable, friendly) and is not spoken; stability 0.35 leans "creative" so the tag actually shows in the read
  $text='[cheerful] [upbeat] '+($lines[$id] -replace '\. ', '... ')
  $body=@{text=$text; model_id='eleven_v3'; voice_settings=@{stability=0.35; similarity_boost=0.8}} | ConvertTo-Json -Depth 4
  try {
    Invoke-WebRequest -Uri ("https://api.elevenlabs.io/v1/text-to-speech/$VOICE"+'?output_format=mp3_44100_96') -Method Post -Headers @{'xi-api-key'=$key; 'Content-Type'='application/json'; 'Accept'='audio/mpeg'} -Body ([Text.Encoding]::UTF8.GetBytes($body)) -OutFile $file | Out-Null
    $chars+=$text.Length; "made  tut_$id  $((Get-Item $file).Length) bytes"
  } catch { $d=''; try { $rd=New-Object IO.StreamReader($_.Exception.Response.GetResponseStream()); $d=' '+$rd.ReadToEnd() } catch {}; "FAIL  tut_$id : $($_.Exception.Message)$d" }
}
# Vega's warnings and calls outside the tutorial: vega_<id>.mp3, read calm and clear
$vega=[ordered]@{
  fuel50 = "Fuel, fifty percent."
  fuel25 = "Fuel low, twenty-five percent."
  fuel10 = "Fuel critical, ten percent."
  # the one-time tips (Tutorial.TIPS), word for word
  tip_radar   = "Press R to pulse the radar. Ore rocks light up with their range."
  tip_boost   = "Hold Shift for the afterburner. Hold Space to cut the engine and drift."
  tip_cockpit = "Press P to fly from the cockpit. Hold the right mouse button to look around."
  tip_stow    = "Press E to stow ore in the cargo ship, then go back out. It all sells together at the Hub."
  tip_raiders = "Press 2 for the autocannon or 3 for rockets, and fire with the left mouse button. Z locks a target."
  tip_flares  = "Press B to drop a flare. The rocket will chase that instead of us."
  tip_front   = "Kill their fighters to fill the meter. When it's full, their battleship is open to attack."
}
foreach ($id in $vega.Keys){
  if ($Only.Count -gt 0 -and $Only -notcontains $id) { continue }
  $file=Join-Path $out ("vega_$id.mp3")
  if ((Test-Path $file) -and -not $Force) { "skip  vega_$id (exists)"; continue }
  $text=($vega[$id] -replace '\. ', '... ')   # a straight read, no audio tag (an earlier version mangled every word with a bad regex)
  $body=@{text=$text; model_id='eleven_v3'; voice_settings=@{stability=0.5; similarity_boost=0.8}} | ConvertTo-Json -Depth 4
  try {
    Invoke-WebRequest -Uri ("https://api.elevenlabs.io/v1/text-to-speech/$VOICE"+'?output_format=mp3_44100_96') -Method Post -Headers @{'xi-api-key'=$key; 'Content-Type'='application/json'; 'Accept'='audio/mpeg'} -Body ([Text.Encoding]::UTF8.GetBytes($body)) -OutFile $file | Out-Null
    $chars+=$text.Length; "made  vega_$id  $((Get-Item $file).Length) bytes"
  } catch { $d=''; try { $rd=New-Object IO.StreamReader($_.Exception.Response.GetResponseStream()); $d=' '+$rd.ReadToEnd() } catch {}; "FAIL  vega_$id : $($_.Exception.Message)$d" }
}
"characters spent: $chars"
