cask "csharpfar-app" do
  arch arm: "arm64", intel: "x64"

  version "1.0.134"
  sha256 arm: "6e6bd9d7b08e5a78b13ee353bdda36fdf1e11e8823ff52f0ff07e13b3a781346",
         intel: "f6928767335d2b1f3c2ae3cab428a552160ab4de02d1d40c5451f5a792739c3a"

  url "https://github.com/DimonSmart/CSharpFar/releases/download/v#{version}/CSharpFar-v#{version}-osx-#{arch}-app.zip"
  name "CSharpFar"
  desc "Far-inspired terminal file manager built with C# and .NET"
  homepage "https://github.com/DimonSmart/CSharpFar"

  depends_on :macos

  app "CSharpFar.app"

  caveats <<~EOS
    CSharpFar.app opens its own native window with an embedded terminal.

    The macOS application is currently unsigned and not notarized. On first launch,
    macOS may require using Open from the Finder context menu.

    For a command-only installation use:
      brew install dimonsmart/csharpfar/csharpfar
  EOS
end
