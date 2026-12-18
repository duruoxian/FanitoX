# Captures the screen, a region anchored to the bottom-right corner, or a window found by its exact title.
# ASCII-only on purpose: Windows PowerShell 5.1 reads scripts in the OEM code page. Pass non-ASCII paths as arguments.
param(
  [string]$Out,
  [int]$DelayMs = 0,
  [int]$CropWidth = 0,
  [int]$CropHeight = 0,
  [int]$MarginRight = 0,
  [int]$MarginBottom = 0,
  [string]$WindowTitle = '',
  [int]$Padding = 24
)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Namespace Shot -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string className, string title);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
public struct RECT { public int Left, Top, Right, Bottom; }
'@
[Shot.Native]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null
if ($DelayMs -gt 0) { Start-Sleep -Milliseconds $DelayMs }
$bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$bitmap = New-Object System.Drawing.Bitmap($bounds.Width, $bounds.Height)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$graphics.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
$graphics.Dispose()

if ($WindowTitle -ne '') {
  # [NullString] passes a real null; a bare $null would become an empty class name and never match.
  $hwnd = [Shot.Native]::FindWindow([NullString]::Value, $WindowTitle)
  if ($hwnd -eq [IntPtr]::Zero) { Write-Host "window '$WindowTitle' not found"; $bitmap.Dispose(); exit 4 }
  $rect = New-Object Shot.Native+RECT
  [Shot.Native]::GetWindowRect($hwnd, [ref]$rect) | Out-Null
  Write-Host "window '$WindowTitle' visible=$([Shot.Native]::IsWindowVisible($hwnd)) rect=$($rect.Left),$($rect.Top),$($rect.Right),$($rect.Bottom)"
  $x = [Math]::Max(0, $rect.Left - $Padding)
  $y = [Math]::Max(0, $rect.Top - $Padding)
  $w = [Math]::Min($bounds.Width - $x, ($rect.Right - $rect.Left) + 2 * $Padding)
  $h = [Math]::Min($bounds.Height - $y, ($rect.Bottom - $rect.Top) + 2 * $Padding)
  $cropRect = New-Object System.Drawing.Rectangle($x, $y, $w, $h)
}
elseif ($CropWidth -gt 0 -and $CropHeight -gt 0) {
  $cropRect = New-Object System.Drawing.Rectangle(($bounds.Width - $MarginRight - $CropWidth), ($bounds.Height - $MarginBottom - $CropHeight), $CropWidth, $CropHeight)
}
else {
  $cropRect = $null
}

if ($null -ne $cropRect) {
  $crop = $bitmap.Clone($cropRect, $bitmap.PixelFormat)
  $bitmap.Dispose()
  $crop.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
  $crop.Dispose()
}
else {
  $bitmap.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
  $bitmap.Dispose()
}
Write-Host "saved $Out ($($bounds.Width)x$($bounds.Height) screen)"
