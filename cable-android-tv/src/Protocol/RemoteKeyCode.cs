namespace AndroidTvRemote.Protocol
{
    // Values match RemoteKeyCode in remotemessage.proto exactly (itself
    // derived from Android's native keycodes.h), trimmed to the codes a TV
    // remote actually uses. Extend as needed -- the full enum has ~300
    // entries covering phone/game-controller/Wear keys that don't apply here.
    public enum RemoteKeyCode
    {
        Unknown = 0,
        Home = 3,
        Back = 4,
        DpadUp = 19,
        DpadDown = 20,
        DpadLeft = 21,
        DpadRight = 22,
        DpadCenter = 23,
        VolumeUp = 24,
        VolumeDown = 25,
        Power = 26,
        Enter = 66,
        Menu = 82,
        Search = 84,
        MediaPlayPause = 85,
        MediaStop = 86,
        MediaNext = 87,
        MediaPrevious = 88,
        MediaRewind = 89,
        MediaFastForward = 90,
        Mute = 91,
        PageUp = 92,
        PageDown = 93,
        Escape = 111,
        Info = 165,
        ChannelUp = 166,
        ChannelDown = 167,
        Tv = 170,
        Guide = 172,
        Dvr = 173,
        Bookmark = 174,
        Captions = 175,
        Settings = 176,
        TvPower = 177,
        TvInput = 178,
        MediaPlay = 126,
        MediaPause = 127,
        VolumeMute = 164,
        AppSwitch = 187,
        Sleep = 223,
        Wakeup = 224,
        LastChannel = 229,
        Assist = 219,
        VoiceAssist = 231,
        // Raw USB HID keyboard usage for the letter E (page 0x07, usage
        // 0x08) -- confirmed via `adb shell getevent` against a real TELUS
        // Optik TV box that its "On Demand" remote button sends this,
        // dispatched to whatever app has focus. No universal Android TV
        // "on demand" keycode exists, so this is the best available mapping
        // for CableMediaKeyConstants.OnDemand on any box running a similar
        // STB client app; harmless no-op otherwise.
        KeyE = 33,
        // Digits 0-9.
        Digit0 = 7, Digit1 = 8, Digit2 = 9, Digit3 = 10, Digit4 = 11,
        Digit5 = 12, Digit6 = 13, Digit7 = 14, Digit8 = 15, Digit9 = 16,
    }
}
