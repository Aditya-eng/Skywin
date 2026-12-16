Add-Type -AssemblyName System.Windows.Forms
$f = New-Object System.Windows.Forms.Form
$f.Text = "Skywin E2E target"; $f.Width = 360; $f.Height = 180; $f.TopMost = $true; $f.StartPosition = "Manual"; $f.Left = 200; $f.Top = 200
$t = New-Object System.Windows.Forms.TextBox; $t.AccessibleName = "Name"; $t.Left = 20; $t.Top = 20; $t.Width = 300
$b = New-Object System.Windows.Forms.Button; $b.Text = "Send"; $b.Left = 20; $b.Top = 60; $b.Width = 100
$b.Add_Click({ $f.Text = "Sent: " + $t.Text })
$f.Controls.Add($t); $f.Controls.Add($b)
$f.WindowState = "Normal"
$f.Add_Load({ $f.WindowState = "Normal" })
[void]$f.ShowDialog()
