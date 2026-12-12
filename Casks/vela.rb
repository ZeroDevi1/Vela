cask "vela" do
  version "1.4.0"
  sha256 "4a4efe46d4afa536e156f2f3654c49fd10251451857503873572071e1128d68b"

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
