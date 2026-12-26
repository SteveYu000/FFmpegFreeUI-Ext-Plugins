Imports System.Diagnostics
Imports System.Runtime.InteropServices
Imports Microsoft.Win32.SafeHandles

''' <summary>每次启动使用独立的匿名 Job。宿主异常退出时，Windows 会关闭最后一个句柄并终止进程树。</summary>
Friend NotInheritable Class ProcessJob
    Private Const JobObjectExtendedLimitInformation As Integer = 9
    Private Const JobObjectLimitKillOnJobClose As UInteger = &H2000UI

    Private Sub New()
    End Sub

    Public Shared Function TryCreate() As SafeFileHandle
        Dim job As SafeFileHandle = Nothing
        Try
            job = CreateJobObject(IntPtr.Zero, Nothing)
            Dim limits As New ExtendedLimitInformation With {.LimitFlags = JobObjectLimitKillOnJobClose}
            If Not job.IsInvalid AndAlso SetInformationJobObject(job, JobObjectExtendedLimitInformation,
                                                                 limits, CUInt(Marshal.SizeOf(Of ExtendedLimitInformation)())) Then
                Return job
            End If
        Catch
            '不支持 Job 时仍可通过 Process.Kill 取消任务。
        End Try
        job?.Dispose()
        Return Nothing
    End Function

    Public Shared Sub TryAssign(job As SafeFileHandle, process As Process)
        If job Is Nothing Then Return
        Try
            If AssignProcessToJobObject(job, process.SafeHandle) Then Return
        Catch
            '外层 Job 可能禁止嵌套。
        End Try
        job.Dispose()
    End Sub

    '按原生 JOBOBJECT_EXTENDED_LIMIT_INFORMATION 顺序展开，SIZE_T 和 ULONG_PTR 随平台位宽变化。
    <StructLayout(LayoutKind.Sequential)>
    Private Structure ExtendedLimitInformation
        Public PerProcessUserTimeLimit, PerJobUserTimeLimit As Long
        Public LimitFlags As UInteger
        Public MinimumWorkingSetSize, MaximumWorkingSetSize As UIntPtr
        Public ActiveProcessLimit As UInteger
        Public Affinity As UIntPtr
        Public PriorityClass, SchedulingClass As UInteger
        Public ReadOperationCount, WriteOperationCount, OtherOperationCount As ULong
        Public ReadTransferCount, WriteTransferCount, OtherTransferCount As ULong
        Public ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed As UIntPtr
    End Structure

    <DllImport("kernel32.dll", CharSet:=CharSet.Unicode)>
    Private Shared Function CreateJobObject(attributes As IntPtr, name As String) As SafeFileHandle
    End Function

    <DllImport("kernel32.dll")>
    Private Shared Function SetInformationJobObject(job As SafeFileHandle, infoClass As Integer,
                                                     ByRef limits As ExtendedLimitInformation, length As UInteger) As Boolean
    End Function

    <DllImport("kernel32.dll")>
    Private Shared Function AssignProcessToJobObject(job As SafeFileHandle, process As SafeProcessHandle) As Boolean
    End Function
End Class
