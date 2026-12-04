$f = "I:\MyGitRepos\JoKiAutomation\JokiAutomation\JokiAutomation\bin\x64\Release\RasPiAutomationLog.txt"
$patterns = @(
 'WARNUNG: Position Control Timeout nach 80s',
 'Position Control abgeschlossen nach',
 '[POSITIONCONTROL_ENTER]',
 '[POSITIONCONTROL_COVER_BEGIN]',
 '[POSITIONCONTROL_COVER_CONFIRMED]',
 '[POSITIONCONTROL_MOVE_BEGIN]',
 '[POSITIONCONTROL_MOVE_COMPLETED]',
 '[POSITIONCONTROL_FINAL_BEGIN]',
 '[POSITIONCONTROL_FINAL_CONFIRMED]',
 '[POSITIONCONTROL_COMPLETED]',
 '[POSITIONCONTROL_EXIT]',
 '[POSITIONCONTROL_CONCURRENCY_WARNING]'
)
foreach ($p in $patterns) {
  $c = (Select-String -Path $f -Pattern $p -SimpleMatch).Count
  Write-Output ("{0} => {1}" -f $p, $c)
}
