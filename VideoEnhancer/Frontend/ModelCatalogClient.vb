Imports System.Threading
Imports System.Threading.Tasks
Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Text.Json
Imports VideoEnhancer

Namespace videoenhancer
    ' 模型目录通过类型化 DLL 服务读取，不再查找 EXE 或解析命令行。
    Friend NotInheritable Class ModelCatalogClient
        Private Sub New()
        End Sub

        Friend Shared Async Function ReadResultAsync(request As BackendRequest, timeout As Integer,
                                                       token As CancellationToken, Optional prefix As Char = "["c) As Task(Of String)
            token.ThrowIfCancellationRequested()
            Using deadline = CancellationTokenSource.CreateLinkedTokenSource(token)
                deadline.CancelAfter(timeout)
                Using job = BackendServiceJob.Start(request, deadline.Token)
                    Dim output = job.Output.ReadToEndAsync()
                    Dim errors = job.Error.ReadToEndAsync()
                    Try
                        Await job.WaitAsync(deadline.Token).ConfigureAwait(False)
                    Catch ex As OperationCanceledException When Not token.IsCancellationRequested
                        Throw New TimeoutException("读取模型目录超时")
                    End Try
                    token.ThrowIfCancellationRequested()
                    Dim diagnostic = Await errors.ConfigureAwait(False)
                    Dim result = Await output.ConfigureAwait(False)
                    If job.ResultCode <> 0 Then Throw New InvalidOperationException(PluginPanel.LastNonEmptyLine(
                        If(String.IsNullOrWhiteSpace(diagnostic), result, diagnostic)))
                    Return result.Split(Convert.ToChar(10)).LastOrDefault(Function(line) line.Trim().StartsWith(prefix))
                End Using
            End Using
        End Function

        Friend Shared Async Function RunModelCatalogAsync(backend As String, interpolation As Boolean,
                                                           token As CancellationToken) As Task(Of List(Of ModelCatalogItem))
            Dim json = Await ReadResultAsync(New BackendRequest(If(interpolation, BackendAction.ListInterpolationCatalog,
                BackendAction.ListModelCatalog)) With {.Backend = backend}, 180000, token).ConfigureAwait(False)
            If String.IsNullOrWhiteSpace(json) Then Return New List(Of ModelCatalogItem)()
            Return JsonSerializer.Deserialize(Of List(Of ModelCatalogItem))(json, New JsonSerializerOptions With {.PropertyNameCaseInsensitive = True}).
                Where(Function(item) item IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(item.Id)).GroupBy(Function(item) item.Id, StringComparer.OrdinalIgnoreCase).
                Select(Function(group) group.First()).ToList()
        End Function

        Friend Shared Function RunInstalledModelCatalog() As List(Of ModelCatalogItem)
            Dim json = ReadResultAsync(New BackendRequest(BackendAction.ListInstalledModelCatalog), 180000, CancellationToken.None).GetAwaiter().GetResult()
            If String.IsNullOrWhiteSpace(json) Then Return New List(Of ModelCatalogItem)()
            Return JsonSerializer.Deserialize(Of List(Of ModelCatalogItem))(json, New JsonSerializerOptions With {.PropertyNameCaseInsensitive = True}).
                Where(Function(item) item IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(item.RelativePath)).ToList()
        End Function

        Friend Shared Async Function RunUserModelListAsync(token As CancellationToken) As Task(Of List(Of UserModelItem))
            Dim json = Await ReadResultAsync(New BackendRequest(BackendAction.ListUserModels), 30000, token).ConfigureAwait(False)
            If String.IsNullOrWhiteSpace(json) Then Return New List(Of UserModelItem)()
            Return JsonSerializer.Deserialize(Of List(Of UserModelItem))(json, New JsonSerializerOptions With {.PropertyNameCaseInsensitive = True})
        End Function
    End Class
End Namespace
