cask "vela" do
  version "1.3.54"
  sha256 "f165e3af4f8669da10bc0ca68069d3f4b9fa1fca5b253d26881984d324e14696"

  url "https://github.com/ZeroDevi1/Vela/releases/download/apple-v#{version}/Vela-macOS-universal.dmg"
  name "Vela"
  desc "Native Jellyfin, Emby, and Navidrome media client"
  homepage "https://github.com/ZeroDevi1/Vela"

  livecheck do
    url :url
    regex(/^apple-v(\d+(?:\.\d+)+)$/i)
    strategy :github_releases
  end

  depends_on macos: ">= :golden_gate"

  app "Vela.app"

  zap trash: [
    "~/Library/Application Scripts/com.zerodevi1.vela",
    "~/Library/Application Support/Vela",
    "~/Library/Caches/com.zerodevi1.vela",
    "~/Library/Caches/Vela",
    "~/Library/Containers/com.zerodevi1.vela",
    "~/Library/Preferences/com.zerodevi1.vela.plist",
    "~/Library/Saved Application State/com.zerodevi1.vela.savedState",
  ]

  caveats <<~EOS
    Vela is ad-hoc signed and not notarized.
    If macOS Gatekeeper blocks the first launch, allow it in:
      System Settings -> Privacy & Security
    or run:
      xattr -dr com.apple.quarantine /Applications/Vela.app
  EOS
end
