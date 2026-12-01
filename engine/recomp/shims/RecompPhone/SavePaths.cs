// For games that save beside themselves (Application.dataPath + "/../", the game's install folder on a Mac):
// on iOS that is inside the read-only app bundle. asmtool "redirect --in" points only the game's save-path
// code here (the profile's "redirect_calls"): dataPath becomes Documents/RecompData, so "<dataPath>/../" is
// Documents, writable, visible in the Files app, and where Steam Cloud's "gameinstall" rule syncs to.
using System.IO;
using UnityEngine;

namespace Recomp
{
    public static class SavePaths
    {
        static string _path;

        public static string get_dataPath()
        {
            if (_path != null) return _path;
            _path = Path.Combine(Application.persistentDataPath, "RecompData");
            Directory.CreateDirectory(_path);   // ".." needs the folder to exist
            Debug.Log("[recomp] saves: the game's install-folder saves go to " + Application.persistentDataPath);
            return _path;
        }
    }
}
