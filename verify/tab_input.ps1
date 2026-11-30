$ErrorActionPreference = 'Stop'
$inject = [Windows.UI.Input.Preview.Injection.InputInjector,Windows.UI.Input.Preview.Injection,ContentType=WindowsRuntime]::TryCreate()
if (!$inject) { throw 'Windows input injection is unavailable.' }
$mouseType = [Windows.UI.Input.Preview.Injection.InjectedInputMouseInfo,Windows.UI.Input.Preview.Injection,ContentType=WindowsRuntime]
$mouseFlags = [Windows.UI.Input.Preview.Injection.InjectedInputMouseOptions,Windows.UI.Input.Preview.Injection,ContentType=WindowsRuntime]
$keyType = [Windows.UI.Input.Preview.Injection.InjectedInputKeyboardInfo,Windows.UI.Input.Preview.Injection,ContentType=WindowsRuntime]
$keyFlags = [Windows.UI.Input.Preview.Injection.InjectedInputKeyOptions,Windows.UI.Input.Preview.Injection,ContentType=WindowsRuntime]
[Console]::WriteLine('ready')
while ($null -ne ($line = [Console]::ReadLine())) {
    $action, $a, $b = $line.Split(' ')
    if ($action -in 'KeyDown','KeyUp') {
        $event = [Activator]::CreateInstance($keyType)
        $event.VirtualKey = [uint16]$a
        if ($action -eq 'KeyUp') { $event.KeyOptions = $keyFlags::KeyUp }
        $inject.InjectKeyboardInput([Windows.UI.Input.Preview.Injection.InjectedInputKeyboardInfo[]]@($event))
    } else {
        $event = [Activator]::CreateInstance($mouseType)
        switch ($action) {
            'Move' {
                $event.MouseOptions = $mouseFlags::Move -bor $mouseFlags::Absolute -bor $mouseFlags::VirtualDesk
                $event.DeltaX = [int]$a
                $event.DeltaY = [int]$b
            }
            'LeftDown' { $event.MouseOptions = $mouseFlags::LeftDown }
            'LeftUp'   { $event.MouseOptions = $mouseFlags::LeftUp }
            'Wheel'    { $event.MouseOptions = $mouseFlags::Wheel; $event.MouseData = [int]$a }
            default    { throw "Unknown input action $action" }
        }
        $inject.InjectMouseInput([Windows.UI.Input.Preview.Injection.InjectedInputMouseInfo[]]@($event))
    }
    [Console]::WriteLine('ok')
}
