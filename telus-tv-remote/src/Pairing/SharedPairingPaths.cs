namespace AndroidTvRemote.Pairing
{
    // The one folder both drivers (the main Android TV driver and the Pairing
    // Utility) read and write. Fixed and outside either driver's own catalog
    // folder (under \user\Data\ThirdParty\, which Crestron Home backs up), so it
    // survives removing/re-adding a device. Forward slashes: the
    // processor's Mono treats a backslash as a filename character.
    internal static class SharedPairingPaths
    {
        public const string BaseDirectory = "/user/Data/ThirdParty/AndroidTvRemote";
    }
}
