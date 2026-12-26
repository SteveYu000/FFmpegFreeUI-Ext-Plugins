Imports System.IO
Imports System.Threading

Friend NotInheritable Class AbAv1WorkDirectory
    Implements IDisposable

    Private Shared ReadOnly Root As String = Path.Combine(PluginEnvironment.PluginDirectory, ".ab-av1-work")
    Private Shared ReadOnly RootLock As New Object()
    Private ReadOnly _lease As FileStream
    Public ReadOnly Property FullName As String

    Public Sub New()
        SyncLock RootLock
            Directory.CreateDirectory(Root)
            If IsReparsePoint(Root) Then Throw New IOException("ab-av1 工作目录不能是重解析点。")
            CleanupOrphans()
            FullName = Path.Combine(Root, "run-" & Guid.NewGuid().ToString("N"))
            Directory.CreateDirectory(FullName)
            Try
                If IsReparsePoint(FullName) Then Throw New IOException("ab-av1 运行目录不能是重解析点。")
                '跨宿主实例持有独占锁。即便任务持续超过一天，清理器也会跳过该目录。
                _lease = File.Open(Path.Combine(FullName, ".lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None)
            Catch
                TryDeleteRun(FullName)
                Throw
            End Try
        End SyncLock
    End Sub

    Private Shared Sub CleanupOrphans()
        Dim cutoff = DateTime.UtcNow.AddHours(-24)
        Try
            For Each candidate In Directory.EnumerateDirectories(Root, "run-*")
                Try
                    If Not IsReparsePoint(candidate) AndAlso Directory.GetLastWriteTimeUtc(candidate) < cutoff Then
                        TryDeleteRun(candidate, checkInUse:=True)
                    End If
                Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                    '其他实例可能已清理该目录。
                End Try
            Next
        Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
            '历史目录清理失败不影响本次任务。
        End Try
    End Sub

    Private Shared Function IsReparsePoint(entry As String) As Boolean
        Return (File.GetAttributes(entry) And FileAttributes.ReparsePoint) <> 0
    End Function

    Private Shared Function TryDeleteRun(runPath As String, Optional checkInUse As Boolean = False) As Boolean
        Dim name = Path.GetFileName(runPath)
        If Not String.Equals(Path.GetDirectoryName(runPath), Root, StringComparison.OrdinalIgnoreCase) OrElse
           Not name.StartsWith("run-", StringComparison.Ordinal) OrElse
           Not Guid.TryParseExact(name.Substring(4), "N", Nothing) Then Return False

        Try
            If IsReparsePoint(Root) OrElse IsReparsePoint(runPath) Then Return False
            '先检查整棵目录树，再由内向外逐项删除。拒绝跟随链接，也不部分清理仍被占用的历史目录。
            Dim pending As New Stack(Of String)()
            Dim entries As New Stack(Of FileSystemInfo)()
            pending.Push(runPath)
            While pending.Count > 0
                For Each entry In New DirectoryInfo(pending.Pop()).EnumerateFileSystemInfos()
                    If (entry.Attributes And FileAttributes.ReparsePoint) <> 0 Then Return False
                    If TypeOf entry Is DirectoryInfo Then
                        pending.Push(entry.FullName)
                    ElseIf checkInUse Then
                        Using probe = File.Open(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.None)
                        End Using
                    End If
                    entries.Push(entry)
                Next
            End While
            For Each entry In entries
                entry.Delete()
            Next
            Directory.Delete(runPath)
            Return True
        Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
            Return False
        End Try
    End Function

    Public Sub Dispose() Implements IDisposable.Dispose
        _lease.Dispose()
        For attempt = 1 To 3
            If TryDeleteRun(FullName) Then Exit For
            If attempt < 3 Then Thread.Sleep(50)
        Next
        SyncLock RootLock
            Try
                If Not IsReparsePoint(Root) Then Directory.Delete(Root, recursive:=False)
            Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                '其他任务仍在使用根目录。
            End Try
        End SyncLock
    End Sub
End Class
