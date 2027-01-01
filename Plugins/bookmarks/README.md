# Bookmarks
An add-on for Grim: add it on the **Add-ons** page. It reads the bookmarks file that any browser exports and makes a tidier one to import again. English and Arabic.
- **The file you choose is never changed.** A copy of the last five is kept in the add-on's folder, and the new one is saved where you say. What you did is kept when Grim closes.
- **Duplicates** (`Tidy.cs`): the same page with another spelling (http or https, www, what ads add) counts as one. The one on the bookmarks bar stays, then the one in the deepest folder, then the oldest.
- **Links that don't work** (`LinkCheck.cs`): each site is asked for the page, at most two links of one site at a time. Only an address that is gone twice is "Doesn't work". A site that turns programs away, has a problem or
  sends you to its front page is "Not sure". Nothing is left out until you press it. Addresses in your own network aren't asked.
- **In place of a dead one**: the page's new address, its copy in the Internet Archive, or **Find similar sites**, which searches the internet and only shows sites that answer. The AI, when there is one, chooses the search words and the order.
- **Folders and titles** (`Sorter.cs`): the AI on this PC suggests folders, you change them, then it sorts 40 links at a time. It only sees numbers, titles and addresses and only answers with numbers and short titles, so it can't lose a link or change
  an address. What it leaves out goes to "Unsorted", and a title with words that weren't there is not taken. Without an AI, titles can still be cleaned by fixed rules.
- **Save as a web page** makes one page with a search box, for any browser, without internet (`BookmarkPage.cs`).
- It shares its AI with Ask Grim: a model is downloaded once, and one in Ollama can be used.
- Tests: `tests/bookmarks` (a pretend internet and a fake model), and `dotnet run --project tests/bookmarks -- real qwen3.5:9b` with a real one in Ollama (in the *Ask Grim* workflow).
