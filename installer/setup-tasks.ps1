param(
    [Parameter(Mandatory)][ValidateSet('sender', 'receiver', 'remove')] [string]$Role,
    [string]$Exe,
    [string]$User
)
# Registers (or removes) the PadBridge scheduled tasks.
#  sender   : at Windows startup, as SYSTEM, no UI (--headless), auto-restart on crash
#  receiver : at user logon, elevated (needed by the virtual pad driver), in the tray
$ErrorActionPreference = 'Stop'

foreach ($n in 'PadBridge Sender', 'PadBridge Receiver') {
    if (Get-ScheduledTask -TaskName $n -ErrorAction SilentlyContinue) {
        Stop-ScheduledTask -TaskName $n -ErrorAction SilentlyContinue
        Unregister-ScheduledTask -TaskName $n -Confirm:$false
    }
}
if ($Role -eq 'remove') { return }

$data = Join-Path $env:ProgramData 'PadBridge'
New-Item -ItemType Directory -Force $data | Out-Null

$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) `
    -MultipleInstances IgnoreNew

if ($Role -eq 'sender') {
    $action = New-ScheduledTaskAction -Execute $Exe -Argument "--headless --log `"$data\sender.log`""
    $trigger = New-ScheduledTaskTrigger -AtStartup
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    Register-ScheduledTask -TaskName 'PadBridge Sender' -Action $action -Trigger $trigger -Principal $principal -Settings $settings | Out-Null
    Start-ScheduledTask -TaskName 'PadBridge Sender'
}
else {
    $action = New-ScheduledTaskAction -Execute $Exe -Argument '--mode receiver --minimized'
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $User
    $principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Highest
    Register-ScheduledTask -TaskName 'PadBridge Receiver' -Action $action -Trigger $trigger -Principal $principal -Settings $settings | Out-Null
}
