Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports System.Reflection

Namespace videoenhancer
    Friend NotInheritable Class HostInputFiles
        Friend Shared Function GetCurrentPrepareFilePaths() As IEnumerable(Of String)
            Dim form = HostAccess.GetDefaultInstance("Form_v6_准备文件")
            If form Is Nothing Then Return Array.Empty(Of String)()
            Const flags = BindingFlags.Instance Or BindingFlags.Public Or BindingFlags.NonPublic
            Dim snapshot = form.GetType().GetMethod("Agent获取文件列表", flags, Nothing, Type.EmptyTypes, Nothing)
            Dim files = TryCast(snapshot?.Invoke(form, Nothing), IEnumerable(Of String))
            If files Is Nothing Then Return Array.Empty(Of String)()
            Return files.Where(Function(path) Not String.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        End Function
    End Class
End Namespace
