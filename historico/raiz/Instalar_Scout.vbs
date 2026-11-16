Option Explicit
Dim shell, fso, script, operation
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")
script = fso.BuildPath(fso.GetParentFolderName(WScript.ScriptFullName), "INSTALADOR_GRAFICO.ps1")
operation = "Ninguna"
If WScript.Arguments.Count > 0 Then
  Select Case LCase(WScript.Arguments(0))
    Case "scout": operation = "Scout"
    Case "semantica": operation = "Semantica"
    Case "comprobar": operation = "Comprobar"
    Case "gpu": operation = "Gpu"
  End Select
End If
shell.Run "powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File """ & script & """ -Operacion " & operation, 0, False
