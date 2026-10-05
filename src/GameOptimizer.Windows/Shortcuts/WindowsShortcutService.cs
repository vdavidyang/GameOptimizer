using System.Runtime.InteropServices;
using System.Security;
using GameOptimizer.Core.Shortcuts;

namespace GameOptimizer.Windows.Shortcuts;

/// <summary>
/// .lnk 快捷方式创建（WScript.Shell COM，经 IDispatch 动态绑定，无外部依赖）。
/// RunAsAdmin 置位 .lnk LinkFlags 的 SLDF_RUN_AS_USER（0x15 字节 0x20 位），与 PS 版一致；
/// 写入前校验文件长度，避免畸形 .lnk 引发越界。
/// </summary>
public sealed class WindowsShortcutService : IShortcutService
{
    /// <summary>WScript.Shell 的 CLSID。</summary>
    private static readonly Guid ShellClsid = new("72C24DD5-D70A-438B-8A42-98424B88AFB8");

    public ShortcutResult Create(ShortcutRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ShortcutPath) || string.IsNullOrWhiteSpace(request.TargetPath))
        {
            return ShortcutResult.Fail("快捷方式路径与目标路径不得为空");
        }

        object? shell = null;
        object? link = null;
        try
        {
            var directory = Path.GetDirectoryName(request.ShortcutPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            shell = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellClsid, throwOnError: true)!);
            if (shell is null)
            {
                return ShortcutResult.Fail("无法创建 WScript.Shell COM 实例");
            }

            link = shell.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, [request.ShortcutPath]);
            if (link is null)
            {
                return ShortcutResult.Fail("CreateShortcut 未返回快捷方式对象");
            }

            var linkType = link.GetType();
            SetProperty(link, linkType, "TargetPath", request.TargetPath);
            SetProperty(link, linkType, "Arguments", request.Arguments);
            SetProperty(link, linkType, "WorkingDirectory", request.WorkingDirectory);
            SetProperty(link, linkType, "Description", request.Description);
            Invoke(link, linkType, "Save");

            if (request.RunAsAdmin)
            {
                MarkRunAsAdmin(request.ShortcutPath);
            }

            return ShortcutResult.Ok(request.ShortcutPath);
        }
        catch (COMException ex)
        {
            return ShortcutResult.Fail($"创建快捷方式失败（COM 0x{ex.ErrorCode:X8}）：{ex.Message}");
        }
        catch (SecurityException ex)
        {
            return ShortcutResult.Fail($"创建快捷方式失败（权限不足）：{ex.Message}");
        }
        catch (Exception ex)
        {
            return ShortcutResult.Fail($"创建快捷方式失败：{ex.Message}");
        }
        finally
        {
            if (link is not null)
            {
                Marshal.FinalReleaseComObject(link);
            }

            if (shell is not null)
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
    }

    private static void SetProperty(object target, Type type, string name, object? value) =>
        type.InvokeMember(name, System.Reflection.BindingFlags.SetProperty, null, target, [value!]);

    private static void Invoke(object target, Type type, string name) =>
        type.InvokeMember(name, System.Reflection.BindingFlags.InvokeMethod, null, target, []);

    private static void MarkRunAsAdmin(string lnkPath)
    {
        var bytes = File.ReadAllBytes(lnkPath);
        if (bytes.Length <= 0x15)
        {
            return;
        }

        bytes[0x15] |= 0x20;
        File.WriteAllBytes(lnkPath, bytes);
    }
}
