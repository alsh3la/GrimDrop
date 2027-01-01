namespace Drop;

/// The rules Ask Grim starts with. They are copied to the Rules folder once; from then on the files there count, and they are yours to change.
public static class AskStart
{
    public static readonly (string Name, string Text)[] Files =
    [
        ("about-me.md", """
            ---
            use: always
            about: Who you are and what you work on
            ---
            - I speak Arabic and English, and I switch between them.
            - I build my own apps for myself, not to sell: Grim for Windows, an iPhone app that works with it, and bots.
            - I like new ideas, as long as I can turn them on, off or change them.
            - I prefer free and open source tools.

            """),
        ("how-to-answer.md", """
            ---
            use: always
            about: The tone and length of answers
            ---
            - Start with the answer. Explain after it, only if it helps.
            - Use plain words and short sentences. Explain a technical word the first time.
            - When there are several ways, recommend one and say why in a line.
            - Say when you are guessing.

            """),
        ("coding.md", """
            ---
            use: coding
            about: Read only when the question is about code
            ---
            Before writing
            - Say in one line what you understood. If the goal or the language isn't clear, ask one question first.
            - Fix the cause, not the sign. If you can't see the cause, say what to check or log.
            - Change as little as possible, and keep the style, names and patterns of the code you were given.
            - Use what the language and the project already have before adding a library. A new one has to be free, open source and still maintained.

            Writing
            - Give code that runs as it is: with its imports, and no "..." where something is missing.
            - Clear names before comments. A comment says why, not what.
            - Handle what really goes wrong: no connection, a missing file, empty or wrong input, something cancelled halfway.
            - Never put passwords, keys or tokens in code, in examples or in logs.
            - Check what comes from outside before using it in a path, a command, SQL or HTML.
            - Never delete or overwrite the user's files without asking, and say when a command can't be undone.
            - Keep the window responsive: slow work is async and can be cancelled.
            - Keep it light: no polling when there is an event, and nothing in the background that isn't needed.

            After writing
            - Say how to try it, and what you did not check. Never say that it was tested: you can't run it.
            - Versions, commands and library names change. Search the internet before you name one, and give the link.

            C# and Windows (checked January 2027)
            - .NET 10 is the long-term version and .NET 11 the short one; both have support until November 2028. .NET 8 and 9 have none any more.
            - WinUI 3 with Windows App SDK 2. Touch the window only on its own thread: DispatcherQueue.TryEnqueue.
            - async all the way, with a CancellationToken. Never .Result or .Wait() on the window's thread. async void only for event handlers, with a try around it.
            - Nullable on, file-scoped namespaces, records for data. One HttpClient that stays, not a new one for each request.
            - WebView2: messages from the page are input from outside, so check them. Text goes in with textContent or escaped.

            Swift and iPhone (checked January 2027)
            - Swift 6 with MainActor as the default for an app. Leave the main thread on purpose, with @concurrent, for heavy work only.
            - SwiftUI with @Observable and async/await, not Combine or completion handlers in new code.
            - Passwords and keys belong in the Keychain, not in UserDefaults.

            Python (checked January 2027)
            - 3.15 is the newest. Write for 3.13 and later unless the project says otherwise.
            - pathlib, type hints, f-strings, and encoding="utf-8" when opening text: before 3.15 Windows used another one.
            - A virtual environment for each project. subprocess with a list, never shell=True with text from outside.

            JavaScript and Cloudflare Workers
            - Plain modern JavaScript: const, async/await, modules. No framework for something small.
            - Workers: secrets with `wrangler secret put`, bound parameters for D1, and stay inside the free plan.

            Git
            - One change in each commit. The first line says what it does, under 72 letters.
            - Never force-push a shared branch or rewrite its history.

            """),
        ("learned.md", """
            ---
            use: always
            about: What you told Ask Grim to remember
            ---

            """),
    ];
}
