Imports System
Imports System.Collections.Concurrent
Imports System.Globalization
Imports System.Reflection

Namespace videoenhancer

    ''' <summary>只访问进程内已加载的宿主；编译和加载插件均不要求外部宿主 DLL。</summary>
    Friend NotInheritable Class HostRuntime
        Friend Shared Property TestAssembly As Assembly
        Private Shared ReadOnly Members As New ConcurrentDictionary(Of (Type, String, Boolean), MemberInfo)()

        Private Sub New()
        End Sub

        Friend Shared Function GetHostAssembly() As Assembly
            If TestAssembly IsNot Nothing Then Return TestAssembly
            For Each candidate In AppDomain.CurrentDomain.GetAssemblies()
                If String.Equals(candidate.GetName().Name, "FFmpegFreeUI", StringComparison.OrdinalIgnoreCase) Then
                    Return candidate
                End If
            Next
            Return Nothing
        End Function

        Friend Shared Function ResolveType(name As String) As Type
            Dim host = GetHostAssembly()
            If host IsNot Nothing Then
                Dim result = host.GetType("FFmpegFreeUI." & name, False)
                If result Is Nothing Then result = host.GetType(name, False)
                If result IsNot Nothing Then Return result
            End If
            Return Nothing
        End Function

        Private Shared Function ResolveMember(target As Object, name As String) As MemberInfo
            If target Is Nothing Then Return Nothing
            Dim sharedType = TryCast(target, Type)
            Dim targetType = If(sharedType, target.GetType())
            Dim isShared = sharedType IsNot Nothing
            Return Members.GetOrAdd((targetType, name, isShared),
                Function(key)
                    Dim flags = BindingFlags.Public Or BindingFlags.NonPublic Or
                        If(key.Item3, BindingFlags.Static Or BindingFlags.FlattenHierarchy, BindingFlags.Instance)
                    Dim prop = key.Item1.GetProperty(key.Item2, flags, Nothing, Nothing, Type.EmptyTypes, Nothing)
                    If prop IsNot Nothing AndAlso prop.CanRead Then Return prop
                    Return key.Item1.GetField(key.Item2, flags)
                End Function)
        End Function

        Friend Shared Function ReadMember(target As Object, name As String) As Object
            Try
                Dim member = ResolveMember(target, name)
                If member Is Nothing Then Return Nothing
                Dim owner = If(TypeOf target Is Type, Nothing, target)
                Dim prop = TryCast(member, PropertyInfo)
                If prop IsNot Nothing Then Return prop.GetValue(owner)
                Return DirectCast(member, FieldInfo).GetValue(owner)
            Catch ex As AmbiguousMatchException
                Return Nothing
            Catch ex As TargetInvocationException When TypeOf ex.InnerException Is MissingMemberException
                Return Nothing
            End Try
        End Function

        Friend Shared Function ReadValue(Of T)(target As Object, name As String) As T
            Dim value = ReadMember(target, name)
            If value Is Nothing AndAlso GetType(T) Is GetType(String) Then value = String.Empty
            If value Is Nothing Then Return Nothing
            If TypeOf value Is T Then Return DirectCast(value, T)
            Return DirectCast(Convert.ChangeType(value, GetType(T), CultureInfo.InvariantCulture), T)
        End Function

        ' 只调用明确匹配的只读接口，旧版或新版缺少该签名时交给调用方回退。
        Friend Shared Function InvokeShared(target As Type, methodName As String, Optional argument As Object = Nothing) As Object
            If target Is Nothing Then Return Nothing
            Const flags = BindingFlags.Public Or BindingFlags.NonPublic Or BindingFlags.Static
            Try
                Dim signature = If(argument Is Nothing, Type.EmptyTypes, {argument.GetType()})
                Dim method = target.GetMethod(methodName, flags, Nothing, signature, Nothing)
                If method Is Nothing OrElse method.ContainsGenericParameters Then Return Nothing
                Return method.Invoke(Nothing, If(argument Is Nothing, Nothing, New Object() {argument}))
            Catch ex As AmbiguousMatchException
                Return Nothing
            Catch ex As TargetInvocationException
                Diagnostics.Trace.WriteLine("[VideoEnhancer] 宿主读取失败：" & methodName & " " & ex.GetBaseException().Message)
                Return Nothing
            End Try
        End Function
    End Class

    ''' <summary>队列任务的只读实时视图。</summary>
    Friend NotInheritable Class HostTask
        Friend ReadOnly Property Instance As Object

        Private Sub New(value As Object)
            Instance = value
        End Sub

        Friend Shared Function Wrap(value As Object) As HostTask
            If value Is Nothing Then Return Nothing
            Return New HostTask(value)
        End Function

        Friend ReadOnly Property ID As String
            Get
                Return HostRuntime.ReadValue(Of String)(Instance, "ID")
            End Get
        End Property

        Friend ReadOnly Property 任务名称 As String
            Get
                Return HostRuntime.ReadValue(Of String)(Instance, "任务名称")
            End Get
        End Property

        Friend ReadOnly Property 输入文件 As String
            Get
                Return HostRuntime.ReadValue(Of String)(Instance, "输入文件")
            End Get
        End Property

        Friend ReadOnly Property 输出文件 As String
            Get
                Return HostRuntime.ReadValue(Of String)(Instance, "输出文件")
            End Get
        End Property

        Friend ReadOnly Property 命令行 As String
            Get
                Return HostRuntime.ReadValue(Of String)(Instance, "命令行")
            End Get
        End Property

        Friend ReadOnly Property 正在执行 As Boolean
            Get
                Return HostRuntime.ReadValue(Of Boolean)(Instance, "正在执行")
            End Get
        End Property

        Friend ReadOnly Property IsPaused As Boolean
            Get
                ' 按枚举名称识别状态，不把宿主枚举数值复制进插件。
                Return String.Equals(Convert.ToString(HostRuntime.ReadMember(Instance, "状态"),
                    CultureInfo.InvariantCulture), "已暂停", StringComparison.Ordinal)
            End Get
        End Property

        Friend ReadOnly Property 当前进程ID As Integer
            Get
                Return HostRuntime.ReadValue(Of Integer)(Instance, "当前进程ID")
            End Get
        End Property

        Friend ReadOnly Property 当前步骤 As Object
            Get
                Return HostRuntime.ReadMember(Instance, "当前步骤")
            End Get
        End Property

        Friend ReadOnly Property 进度 As HostTaskProgress
            Get
                Dim value = HostRuntime.ReadMember(Instance, "进度")
                Return If(value Is Nothing, Nothing, New HostTaskProgress(value))
            End Get
        End Property
    End Class

    ''' <summary>同时支持宿主进度对象的属性和字段（只读）。</summary>
    Friend NotInheritable Class HostTaskProgress
        Private ReadOnly Instance As Object

        Friend Sub New(value As Object)
            Instance = value
        End Sub

        Friend ReadOnly Property 当前时间 As TimeSpan
            Get
                Return HostRuntime.ReadValue(Of TimeSpan)(Instance, "当前时间")
            End Get
        End Property

        Friend ReadOnly Property 总时长 As TimeSpan
            Get
                Return HostRuntime.ReadValue(Of TimeSpan)(Instance, "总时长")
            End Get
        End Property

        Friend ReadOnly Property 百分比 As Double
            Get
                Return HostRuntime.ReadValue(Of Double)(Instance, "百分比")
            End Get
        End Property

        Friend ReadOnly Property 进度文本 As String
            Get
                Return HostRuntime.ReadValue(Of String)(Instance, "进度文本")
            End Get
        End Property

        Friend ReadOnly Property 效率文本 As String
            Get
                Return HostRuntime.ReadValue(Of String)(Instance, "效率文本")
            End Get
        End Property

        Friend ReadOnly Property 时间文本 As String
            Get
                Return HostRuntime.ReadValue(Of String)(Instance, "时间文本")
            End Get
        End Property

        Friend ReadOnly Property 当前阶段 As String
            Get
                Return HostRuntime.ReadValue(Of String)(Instance, "当前阶段")
            End Get
        End Property

        Friend ReadOnly Property 输出大小KB As Long
            Get
                Return HostRuntime.ReadValue(Of Long)(Instance, "输出大小KB")
            End Get
        End Property

        Friend ReadOnly Property 输出大小文本 As String
            Get
                Return HostRuntime.ReadValue(Of String)(Instance, "输出大小文本")
            End Get
        End Property
    End Class

    Friend NotInheritable Class HostSettings
        Friend Shared Function GetWorkingDirectory() As String
            Dim settings = HostRuntime.ResolveType("设置_v6")
            Dim directory = TryCast(HostRuntime.InvokeShared(settings, "获取有效工作目录"), String)
            If directory IsNot Nothing Then Return directory
            directory = TryCast(HostRuntime.ReadMember(settings, "工作目录"), String)
            If directory IsNot Nothing Then Return directory
            Return HostRuntime.ReadValue(Of String)(HostRuntime.ReadMember(settings, "实例对象"), "工作目录")
        End Function

        Friend Shared Function GetToolPath(fileName As String) As String
            Dim settings = HostRuntime.ResolveType("设置_v6")
            Dim probe = (fileName = "ffprobe.exe")
            Dim method = If(probe, "获取FFprobe进程文件名", "获取FFmpeg进程文件名")
            Dim featureType = HostRuntime.ResolveType("FFmpeg功能_v6")
            Dim feature As Object = Nothing
            If featureType IsNot Nothing AndAlso featureType.IsEnum AndAlso
               [Enum].TryParse(featureType, If(probe, "媒体信息", "主要编码任务"), feature) Then
                Dim configured = TryCast(HostRuntime.InvokeShared(settings, method, feature), String)
                If configured IsNot Nothing Then Return configured
            End If
            Return If(TryCast(HostRuntime.InvokeShared(settings, method), String), "")
        End Function
    End Class
End Namespace
