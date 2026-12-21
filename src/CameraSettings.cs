using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace ThermalCamera;

internal sealed class CameraSettings
{
    private const string KeyboardHelp =
        "Choose one key name from the list. Names are case-insensitive. None disables the command.\n" +
        "Letters: A B C D E F G H I J K L M N O P Q R S T U V W X Y Z.\n" +
        "Number row: Alpha0 Alpha1 Alpha2 Alpha3 Alpha4 Alpha5 Alpha6 Alpha7 Alpha8 Alpha9.\n" +
        "Function keys: F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12 F13 F14 F15.\n" +
        "Arrow and navigation keys: UpArrow DownArrow LeftArrow RightArrow Home End PageUp PageDown Insert Delete.\n" +
        "Other keys: Return Space Tab Backspace Escape Clear Pause Break Help Print SysReq Menu CapsLock Numlock ScrollLock.\n" +
        "Modifiers: LeftShift RightShift LeftControl RightControl LeftAlt RightAlt AltGr LeftWindows RightWindows LeftCommand RightCommand.\n" +
        "Numeric keypad: Keypad0 Keypad1 Keypad2 Keypad3 Keypad4 Keypad5 Keypad6 Keypad7 Keypad8 Keypad9 KeypadEnter KeypadPeriod KeypadDivide KeypadMultiply KeypadMinus KeypadPlus KeypadEquals.\n" +
        "Punctuation: Quote DoubleQuote BackQuote Comma Period Semicolon Colon Slash Backslash Minus Plus Equals LeftBracket RightBracket LeftParen RightParen LeftCurlyBracket RightCurlyBracket Less Greater Question Exclaim At Hash Dollar Percent Ampersand Asterisk Caret Underscore Pipe Tilde.\n" +
        "Escape also closes the fullscreen thermal view. Configure Select, Cancel, and weapon switching in the game settings.";

    private readonly ConfigEntry<string> fullscreen, boxes, ccip, mfd;
    internal KeyCode Fullscreen => Key(fullscreen, KeyCode.LeftArrow);
    internal KeyCode Boxes => Key(boxes, KeyCode.DownArrow);
    internal KeyCode Ccip => Key(ccip, KeyCode.RightArrow);
    internal KeyCode Mfd => Key(mfd, KeyCode.UpArrow);
    internal readonly ConfigEntry<int> MfdNumber, Resolution, RefreshHz;
    internal readonly ConfigEntry<float> Sensitivity, Range, Lod;
    internal readonly ConfigEntry<bool> ContactCard, FollowStockTarget;

    internal CameraSettings(ConfigFile previous)
    {
        var path = Path.Combine(Paths.ConfigPath, "ThermalCamera.ini");
        var migrate = !File.Exists(path) && File.Exists(previous.ConfigFilePath);
        var file = new ConfigFile(path, false) { SaveOnConfigSet = false };
        var previousKey = migrate ? previous.Bind("Controls", "Toggle", KeyCode.F1).Value : KeyCode.LeftArrow;
        fullscreen = file.Bind("Controls", "Toggle", (previousKey == KeyCode.F1 ? KeyCode.LeftArrow : previousKey).ToString(), "Open or close the fullscreen thermal view.\n" + KeyboardHelp);
        boxes = file.Bind("Controls", "Boxes", nameof(KeyCode.DownArrow), "Show or hide contact boxes.");
        ccip = file.Bind("Controls", "Ccip", nameof(KeyCode.RightArrow), "Toggle the bombsight in the fullscreen thermal view.");
        mfd = file.Bind("Controls", "Mfd", nameof(KeyCode.UpArrow), "Toggle the thermal feed on the cockpit Target MFD.");
        MfdNumber = file.Bind("MFD", "Number", 1,
            "Target MFD number. 1 is the default cockpit display; 2 and above select additional displays in aircraft hierarchy order.");
        Sensitivity = file.Bind("Controls", "MouseSensitivity",
            migrate ? previous.Bind("Controls", "MouseSensitivity", 0.65f).Value : 0.65f,
            new ConfigDescription("Fullscreen mouse sensitivity at 1x.", new AcceptableValueRange<float>(0.05f, 3f)));
        Range = file.Bind("Rendering", "RangeMetres", migrate ? previous.Bind("Rendering", "RangeMetres", 100000f).Value : 100000f,
            new ConfigDescription("Minimum camera draw distance in metres.", new AcceptableValueRange<float>(20000f, 180000f)));
        Lod = file.Bind("Rendering", "LodMultiplier", migrate ? previous.Bind("Rendering", "LodMultiplier", 2f).Value : 2f,
            new ConfigDescription("Detail multiplier while rendering the thermal feed.", new AcceptableValueRange<float>(1f, 4f)));
        Resolution = file.Bind("Rendering", "Resolution", 1024,
            new ConfigDescription("Square thermal texture size", new AcceptableValueRange<int>(128, 2048)));
        RefreshHz = file.Bind("Rendering", "RefreshHz", 30,
            new ConfigDescription("Sensor refresh rate", new AcceptableValueRange<int>(1, 144)));
        ContactCard = file.Bind("Tracking", "ContactCard", true, "Show the selected or centred contact on the fullscreen HUD.");
        FollowStockTarget = file.Bind("Tracking", "FollowStockTarget", true,
            "Follow the latest target selected in the game's lock list.");
        file.Save();
    }

    private static KeyCode Key(ConfigEntry<string> key, KeyCode fallback) =>
        Enum.TryParse<KeyCode>(key.Value, true, out var value) && Enum.IsDefined(typeof(KeyCode), value) ? value : fallback;
}
