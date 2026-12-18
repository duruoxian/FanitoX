using System.Security.Principal;

namespace Fanito.Core;

internal static class Elevation
{
    public static bool IsAdmin()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.Owner is not null && identity.Owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        }
        catch
        {
            return false;
        }
    }
}
