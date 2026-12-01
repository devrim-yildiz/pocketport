// Switches the player sets in the iOS Settings app (the port's Settings.bundle, from the profile's
// "settings"). Unity's PlayerPrefs are NSUserDefaults on iOS, the same store Settings.bundle writes to.
// asmtool "gate" calls On() from inside game methods (the profile's "pref_gates").
using UnityEngine;

namespace Recomp
{
    public static class Switches
    {
        public static bool On(string key) => PlayerPrefs.GetInt(key, 0) != 0;
    }
}
