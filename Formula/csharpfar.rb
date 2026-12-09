class Csharpfar < Formula
  desc "Cross-platform, Far-inspired file manager built with C# and .NET"
  homepage "https://github.com/DimonSmart/CSharpFar"

  depends_on :macos

  on_macos do
    on_arm do
      url "https://github.com/DimonSmart/CSharpFar/releases/download/v1.0.135/CSharpFar-v1.0.135-osx-arm64.tar.gz"
      sha256 "bd8e9bfa740a71ed585b1361bf30a7f06ad700f3f1b06e5d7955d1d888a4d91d"
    end

    on_intel do
      url "https://github.com/DimonSmart/CSharpFar/releases/download/v1.0.135/CSharpFar-v1.0.135-osx-x64.tar.gz"
      sha256 "5b49e95a24fc70bb104cde62336e0fdca8cc00455f90ee0bc2d02a38d00aa2fa"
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
