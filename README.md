# iPhone app 0.0.30.3

A real C# app, not a website: the same source files as the Windows app (`0.0.30.3/client/desktop/src`) and the phone screens of the Android app (`phone app/android/0.0.30.3`). Runs on iPhones and iPads with iOS 16.4 or newer.

A few of those shared files have to be a little different for an iPhone. They are in the `changed` folder, and only the iPhone build uses them, so the Windows and Android apps of 0.0.30.3 stay exactly as they were built.

Apple only lets iPhone apps be built on a Mac. GitHub lends one for free, so you don't need your own.

## Building it on GitHub
1. Double-click **github-zip.bat**. It makes `platmo-iphone.zip` here. Your server address, accounts, keys and passwords are not in it, but the source code is: in a public project everyone can read it.
2. Only the first time: open the file in `.github/workflows` of your GitHub project, press the pencil, replace everything with the text of `iphone.yml` from this folder, and commit. Upload the zip (step 3) before this, or the first run finds nothing to build.
3. In the project: **Add file > Upload files**, drop `platmo-iphone.zip`, commit.
4. Under **Actions** a run starts. It has two parts: **App file for a real iPhone** and **Try it in a pretend iPhone**. When it is done, its page has `PlatMO-ipa` (the app) and `pictures-and-log` at the bottom.

## Putting it on an iPhone
Without a paid Apple Developer account (99 dollars a year), the app is put on with **Sideloadly** on a computer and a normal Apple account. It then runs for 7 days, after that it has to be put on again. With the paid account it can be shared through TestFlight.

The app asks for the server address when you log in.

## What an iPhone doesn't allow
- **Sharing its own screen.** Apple only allows it through a separate add-on, which has to be tried on a real iPhone. Watching and controlling others works the same as on Android.
- **Being controlled by someone else.** Apple doesn't allow it.
- **Being woken for messages and calls while the app is closed.** That needs Apple's push service and the paid account. Without it, messages come when you open the app, and now and then when iOS lets it look. A call you are already in goes on in the background.
- **Hiding a view-once message from screenshots.**

`phone.config.json` holds the name, the app's id and the server. The server is always left out of the zip.

`SelfTest.cs`, `try-server.js` and `on-github.sh` are what GitHub runs. The self test is only in the app for the pretend iPhone.
