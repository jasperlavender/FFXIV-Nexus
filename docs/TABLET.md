# Set up a tablet or phone

Open this page on the device itself if you like. You don't need to email or copy any files: the device gets the one file it needs straight from your PC.

**First, on your PC:** install the [Nexus plugin](../README.md#install-the-plugin) or Nexus Suite, and do its firewall step.

## 1. Open your PC's set-up page

1. On your PC, look up the **set-up address**. It looks like `http://192.168.1.20:47800`.
   - Plugin: type `/nexus` in the game.
   - Nexus Suite: double-click its icon near the Windows clock. It's on the **Tablet** page.
2. On the device, connect to the same Wi-Fi as the PC. Type that address into **Safari** (iPad, iPhone) or **Chrome** (Android), with `http://` and without an `s`.

## 2. Follow the steps there

**iPad or iPhone**

1. Tap **Get the certificate**, then **Allow**.
2. Open **Settings**, tap **Profile Downloaded**, then **Install**.
3. Go to **Settings > General > About > Certificate Trust Settings** and turn on **Nexus Local CA**.
4. Go back to the page, tap **Open Nexus**, then **Share > Add to Home Screen**. Open Nexus from the Home Screen.

**Android**

1. Tap **Save the certificate**. If Chrome asks, keep the file.
2. Open **Settings**, search for **CA certificate**, choose **Install anyway**, and pick the file from Downloads.
3. Go back to the page and tap **Open Nexus**. For full screen, choose **Add to Home screen** in Chrome's menu.

## 3. Pair it

Press **Pair a tablet** on your PC and type the 6-digit code on the device. You only do this once.

## Questions

**Why isn't the certificate here on GitHub?** Every PC makes its own, and a device only needs the one from your PC. One shared file for everyone would let strangers pretend to be your PC.

**Is it safe?** The certificate only works for home-network addresses, never for websites. Set up on your own home network, not on public Wi-Fi. The set-up page shows a fingerprint that you can compare with the one on your PC.

**The page doesn't open.** Check that the address starts with `http://`, that both are on the same Wi-Fi and not a guest network, and that the firewall step is done. Nexus 0.2.3 and older don't have this page, so update first.

**It says it isn't connected.** Nexus reconnects by itself. If it doesn't within half a minute, tap **Reload**. If your router gave the PC a new address, use the new one.
