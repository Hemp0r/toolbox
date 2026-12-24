using System.Security;

namespace Toolbox.Desktop.Platform.Mac;

/// <summary>Die Datei in ~/Library/LaunchAgents. macOS liest sie bei der nächsten Anmeldung.</summary>
public static class LaunchAgent
{
    public static string Content(string label, string program) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
          <key>Label</key>
          <string>{SecurityElement.Escape(label)}</string>
          <key>ProgramArguments</key>
          <array>
            <string>{SecurityElement.Escape(program)}</string>
          </array>
          <key>ProcessType</key>
          <string>Interactive</string>
          <key>RunAtLoad</key>
          <true/>
        </dict>
        </plist>

        """;
}
