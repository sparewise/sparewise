using System.Runtime.InteropServices;

namespace DevStorage.App;

/// <summary>
/// Whether Windows started the Store copy through its startup task, read with plain COM calls.
/// The projected Windows API (Windows.ApplicationModel.AppInstance) needs the 53 MB Windows SDK
/// projection in the package for this one question; these few calls need nothing.
/// Vtable slots come from Windows.ApplicationModel.winmd: IUnknown 0-2, IInspectable 3-5, then
/// IAppInstanceStatics: RecommendedInstance 6, GetActivatedEventArgs 7; IActivatedEventArgs: Kind 6.
/// </summary>
public static unsafe class StoreActivation
{
    private const string AppInstanceClass = "Windows.ApplicationModel.AppInstance";
    private static readonly Guid IAppInstanceStatics = new("9d11e77f-9ea6-47af-a6ec-46784c5ba254");
    private static readonly Guid IActivatedEventArgs = new("cf651713-cd08-4fd8-b697-a281b6544e2e");

    /// <summary>ActivationKind.StartupTask.</summary>
    public const int StartupTaskKind = 1020;

    /// <summary>The activation kind, or null when Windows does not say (for example, not packaged).</summary>
    public static int? Kind()
    {
        nint className = 0, statics = 0, args = 0, iargs = 0;
        try
        {
            if (WindowsCreateString(AppInstanceClass, (uint)AppInstanceClass.Length, out className) != 0) return null;
            var iid = IAppInstanceStatics;
            if (RoGetActivationFactory(className, ref iid, out statics) != 0 || statics == 0) return null;

            var vtbl = *(nint**)statics;
            var getArgs = (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[7];
            if (getArgs(statics, &args) != 0 || args == 0) return null;

            var argsIid = IActivatedEventArgs;
            if (Marshal.QueryInterface(args, ref argsIid, out iargs) != 0 || iargs == 0) return null;
            var getKind = (delegate* unmanaged[Stdcall]<nint, int*, int>)(*(nint**)iargs)[6];
            int kind;
            return getKind(iargs, &kind) == 0 ? kind : null;
        }
        finally
        {
            if (iargs != 0) Marshal.Release(iargs);
            if (args != 0) Marshal.Release(args);
            if (statics != 0) Marshal.Release(statics);
            if (className != 0) WindowsDeleteString(className);
        }
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, uint length, out nint hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(nint activatableClassId, ref Guid iid, out nint factory);
}
