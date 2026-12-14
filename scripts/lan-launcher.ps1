# Loaded by Windows PowerShell 5.1. Keep UTF-8 BOM for Vietnamese labels.
function Resolve-LanPackage {
    param([int] $NodeId, [string] $Location)
    $location = $Location.Trim().Trim('"')
    if (!$location) { throw 'Hãy chọn thư mục gói của máy này.' }
    $item = Get-Item -LiteralPath $location -ErrorAction Stop
    if (!$item.PSIsContainer -and $item.Name -ne 'profile.json') { throw 'Hãy chọn thư mục hoặc file profile.json.' }
    $dir = if ($item.PSIsContainer) { $item.FullName } else { $item.DirectoryName }
    $leaf = if ($NodeId -eq 3) { 'controller' } else { "S$NodeId" }
    if (Test-Path -LiteralPath (Join-Path $dir "$leaf/profile.json") -PathType Leaf) {
        $dir = Join-Path $dir $leaf
    } elseif ($NodeId -eq 3 -and (Split-Path $dir -Leaf) -eq 'S3') {
        $dir = Join-Path (Split-Path $dir -Parent) 'controller'
    }
    $file = Join-Path $dir 'profile.json'
    if (!(Test-Path -LiteralPath $file -PathType Leaf) -or !(Test-Path -LiteralPath (Join-Path $dir 'source-manifest.json') -PathType Leaf)) {
        throw "Gói $leaf thiếu profile.json hoặc source-manifest.json."
    }
    $profile = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
    if (!$profile.lanSessionId -or $profile.profileId -ne $profile.lanSessionId) { throw 'Chọn gói của phiên, không chọn thư mục cases.' }
    if ($NodeId -eq 3) {
        if ($profile.mode -ne 'LAN') { throw 'S3 cần thư mục controller của phiên.' }
        $s3 = Join-Path (Split-Path $dir -Parent) 'S3/profile.json'
        if (!(Test-Path -LiteralPath $s3 -PathType Leaf)) { throw 'Cần đặt S3 và controller cạnh nhau trong cùng bộ phiên.' }
        $peer = Get-Content -LiteralPath $s3 -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($peer.mode -ne 'LAN_NODE' -or $peer.localNodeId -ne 3 -or $peer.lanSessionId -ne $profile.lanSessionId) {
            throw 'Gói S3 và controller khác phiên.'
        }
    } elseif ($profile.mode -ne 'LAN_NODE' -or $profile.localNodeId -ne $NodeId) {
        throw "Máy này cần đúng gói S$NodeId."
    }
    if ((@($profile.nodes | Sort-Object id | ForEach-Object { $_.id }) -join ',') -ne '1,2,3') { throw 'Thiếu bảng ba máy trong gói.' }
    $path = if ($NodeId -eq 3) { $file } else { $dir }
    return [pscustomobject]@{ Path=$path; Profile=$profile; Folder=$dir }
}

function Show-LanLauncher {
    param([int] $NodeId, [string] $DefaultPath, [string[]] $LocalIps)
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    [Windows.Forms.Application]::EnableVisualStyles()
    $form = [Windows.Forms.Form]::new()
    $form.Text = "DE6  ·  Khởi động LAN S$NodeId"
    $form.StartPosition = 'CenterScreen'
    $form.FormBorderStyle = 'FixedDialog'
    $form.MaximizeBox = $false
    $form.Font = [Drawing.Font]::new('Segoe UI',10)
    $form.AutoScaleMode = 'Dpi'
    $form.ClientSize = [Drawing.Size]::new(614,415)
    $form.BackColor = [Drawing.Color]::FromArgb(242,246,250)
    $form.ForeColor = [Drawing.Color]::FromArgb(29,43,63)
    $state = @{ Result=$null; Folder='' }
    function Add-LanField($kind, $caption, $x, $y, $width, $height) {
        $control = New-Object ("System.Windows.Forms." + $kind)
        $control.Text = $caption
        $control.SetBounds($x,$y,$width,$height)
        if ($kind -eq 'Button') { $control.BackColor = 'White'; $control.FlatStyle = 'Flat' }
        $form.Controls.Add($control)
        return $control
    }
    $isController = $NodeId -eq 3
    $role = if ($isController) { 'Dashboard và Agent' } else { 'Agent' }
    $title = Add-LanField Label "    S$NodeId   /   $role" 0 0 614 58
    $title.Font = [Drawing.Font]::new('Segoe UI',15,[Drawing.FontStyle]::Bold)
    $title.TextAlign = 'MiddleLeft'
    $title.BackColor = [Drawing.Color]::FromArgb(16,30,51)
    $title.ForeColor = 'White'
    $caption = if ($isController) { 'Thư mục phiên LAN hoặc controller' } else { "Thư mục gói S$NodeId đã giải nén" }
    $null = Add-LanField Label $caption 22 74 545 24
    $folder = Add-LanField TextBox $DefaultPath 22 101 433 28
    $browse = Add-LanField Button 'Chọn thư mục…' 464 97 128 34
    $boxes = @()
    foreach ($id in 1,2,3) {
        $x = 22+($id-1)*193
        $label = if ($id -eq $NodeId) { "S$id  ·  Máy này" } else { "S$id" }
        $null = Add-LanField Label $label $x 151 180 23
        $boxes += Add-LanField TextBox '' $x 178 180 28
    }
    $null = Add-LanField Label ("IPv4 máy này   " + ($LocalIps -join '   ·   ')) 22 218 570 42
    $note = Add-LanField Label 'Chọn đúng gói. Dùng cùng bảng IP trên cả ba máy.' 22 263 570 77
    $start = Add-LanField Button "Mở $role" 368 351 224 41
    $start.BackColor = [Drawing.Color]::FromArgb(0,125,119)
    $start.ForeColor = 'White'
    $form.AcceptButton = $start
    $cancel = Add-LanField Button 'Đóng' 270 351 86 41
    $cancel.DialogResult = 'Cancel'
    $form.CancelButton = $cancel
    if ($isController) {
        $create = Add-LanField Button 'Tạo phiên LAN mới…' 22 351 205 41
        $create.Add_Click({ $state.Result = @{ Create=$true }; $form.Close() })
    }
    function Show-LanError([string] $message) {
        $note.ForeColor = [Drawing.Color]::Firebrick
        $note.Text = $message
    }
    function Update-LanFields {
        $package = Resolve-LanPackage $NodeId $folder.Text
        if ($state.Folder -ne $package.Folder) {
            $state.Folder = $package.Folder
            $folder.Text = $package.Folder
            foreach ($node in $package.Profile.nodes) { $boxes[$node.id-1].Text = $node.host }
            if ($LocalIps.Count -eq 1) { $boxes[$NodeId-1].Text = $LocalIps[0] }
            $note.ForeColor = $form.ForeColor
            $note.Text = "Phiên $($package.Profile.lanSessionId)  ·  Kiểm tra IP trước khi chạy. Giữ cửa sổ Agent mở và nhập mật khẩu bàn giao khi được hỏi."
        }
        return $package
    }
    $browse.Add_Click({
        $picker = [Windows.Forms.FolderBrowserDialog]::new()
        try {
            $picker.Description = $caption
            $picker.ShowNewFolderButton = $false
            if ($state.Folder) { $picker.SelectedPath = $state.Folder }
            if ($picker.ShowDialog($form) -eq 'OK') {
                $folder.Text = $picker.SelectedPath
                $null = Update-LanFields
            }
        } catch { Show-LanError $_.Exception.Message } finally { $picker.Dispose() }
    })
    $folder.Add_Leave({ if ($folder.Text.Trim()) { try { $null = Update-LanFields } catch { Show-LanError $_.Exception.Message } } })
    $start.Add_Click({
        try {
            $prior = $state.Folder
            $package = Update-LanFields
            if ($prior -ne $state.Folder) { return }
            $addresses = @($boxes | ForEach-Object { $_.Text.Trim() })
            if ($addresses | Where-Object { $_ -match '^(127\.|169\.254\.)' }) { throw 'Hãy nhập IPv4 LAN của ba máy.' }
            Assert-LanInputs -NodeId $NodeId -Addresses $addresses -Profile $package.Profile
            $state.Result = @{ Create=$false; Path=$package.Path; Addresses=$addresses }
            $form.Close()
        } catch { Show-LanError $_.Exception.Message }
    })
    try {
        if ($DefaultPath) { try { $null = Update-LanFields } catch { Show-LanError $_.Exception.Message } }
        $null = $form.ShowDialog()
        return $state.Result
    } finally { $form.Dispose() }
}
