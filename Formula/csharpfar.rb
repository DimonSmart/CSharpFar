class Csharpfar < Formula
  desc "Cross-platform, Far-inspired file manager built with C# and .NET"
  homepage "https://github.com/DimonSmart/CSharpFar"

  depends_on :macos

  on_macos do
    on_arm do
      url "https://github.com/DimonSmart/CSharpFar/releases/download/v1.0.136/CSharpFar-v1.0.136-osx-arm64.tar.gz"
      sha256 "14d4aff4a62ed6faa44eb3e6d3c06335821f680155d386d00a681e12432cb452"
    end

    on_intel do
      url "https://github.com/DimonSmart/CSharpFar/releases/download/v1.0.136/CSharpFar-v1.0.136-osx-x64.tar.gz"
      sha256 "22cc23427474bc5d2f4a314455a2cc6aee31fc74dfd6d7dc944ff8a43a323a50"
    end
  end

  def install
    libexec.install "csharpfar"
    libexec.install "bundled-extensions" if File.directory?("bundled-extensions")
    bin.install_symlink libexec/"csharpfar"
  end

  test do
    assert_match version.to_s, shell_output("#{bin}/csharpfar --version")
  end
end
