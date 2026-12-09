# Localisation

Templing's text is all in one place, ready to translate. It ships in English only for now. Adding a language means
adding a file and one line of code; nothing on a screen needs to change.

## Where the text lives

- **`src/Templing/Resources/Strings.resx`** holds every piece of UI text, in English. The build generates the
  `Templing.Strings` class from it, with one property per string (`Strings.Plans_New`), so code reads text the same way
  in every language and a missing key won't compile.
- Keys are `Area_What` (`Library_AddFirst`, `Stats_PracticeTime`). Shared words are `Common_*` (`Common_Save`,
  `Common_Deleted`). The `<comment>` on a string tells a translator where it appears and what each `{0}` is.
- **`Services/Languages.cs`** lists the languages (`Languages.All`), picks the one to run in, and holds the plural rules.
- **`Services/TextExtensions.cs`** has the helpers for plurals, lists, capitals and text with bold parts (below).

## Adding a language

1. Copy `Strings.resx` to `Strings.<code>.resx` beside it, where `<code>` is the two-letter ISO code (`de`, `fr`, `ja`).
   Translate the `<value>`s and keep the names. A string the file leaves out stays English.
2. Add the language to `Languages.All` in `Services/Languages.cs`, with its name written in that language
   (`new("de", "Deutsch")`). Add its code to `templingLanguages` in `wwwroot/index.html` too, in the same order:
   the boot script picks the language from it.
3. If the language's plural rules aren't in `Languages.PluralCategory` yet, add a case (see [Plurals](#plurals)).
4. Run the tests. `LanguageTests` checks that every translation is in `Languages.All` and `templingLanguages` (and
   the other way round), that a translation has only keys the English has, with the same `{0}`s, and that plurals
   stay plurals.

Settings now shows a **Language** section, which only appears once there's more than one language. The build turns each
`.resx` into a satellite assembly, which Blazor downloads only for the language the app starts in.

### Strings that need care

- **Placeholders** are positional: `{0}`, `{1}`. A translation may reorder them but must keep every one. Formats work
  too: `{0:P0}` is a percentage in the language's style.
- **Text that ends up inside another string** says so in its comment: "Lower case: it follows other words", or "Starts
  with a space" (`Unit_BpmSuffix` is ` bpm`, after a number). `Common_SentenceJoin`, `Common_ListSeparator` and
  `Time_Join` are the spaces and commas between parts. Set them for languages that don't use spaces (`""` for Japanese).
- **`Common_LowerCaseInSentence`** is `true` in English, where a feature's name ("Speed trainer") goes lower case inside
  a sentence ("Enable speed trainer"). Set it to `false` for languages that keep the capital (German nouns).
- **Dates** are .NET format patterns, not text: `Date_Day` is `ddd d MMM` ("Sat 14 Nov"), `Date_Today` is
  `dddd d MMMM`. Reorder them for the language (`ddd, d. MMM` in German). Day and month names come from the culture.
- **Lists of words** split on `|`: `Section_SongParts` (the section names offered for a song).
- **`Csv_Header`**: the log export's column names, separated by commas. Keep seven, and no commas inside a name. The header
  and the Feel words are translated; dates and numbers keep one format (ISO dates, `2026-03-02`, and `.` decimals), so spreadsheets
  read them the same way.
- **`Sound_*`** are the click sounds' names. `ClickSounds` looks them up by the word in the sound's id (`Perc_Tamb_B` →
  `Sound_Tamb`).

## Plurals

A count picks its words from a string with one form per plural category, separated by `|`:

```
one={0} step|other={0} steps
```

`{0}` is the count, formatted for the language. Any other arguments are `{1}`, `{2}`…. In code:

```csharp
Strings.Plans_StepCount.Plural(n)               // "1 step", "5 steps"
Strings.PlanDialog_SelectPiece.Plural(n, "2")   // {1} = "2"
```

A translation lists the categories its language has (CLDR: `zero`, `one`, `two`, `few`, `many`, `other`). Russian, for
example, needs `one={0} шаг|few={0} шага|many={0} шагов|other={0} шага`. A missing category falls back to `other`, so
every plural needs that one. `Languages.PluralCategory` holds the integer rules for the languages it lists. Add a case
for a new language whose rules differ (from the [CLDR plural rules](https://www.unicode.org/cldr/charts/latest/supplemental/language_plural_rules.html)),
with a test in `LanguageTests.Plural_categories`.

## Writing UI text in code

- **Never a literal.** Put the English in `Strings.resx` with a comment, and read it with `Strings.Key`. `LanguageTests`
  fails on a string nothing uses.
- **Never build a sentence from pieces** ("Last run " + ago). Write the whole sentence with placeholders
  (`Plans_LastRunAgo` = `Last run {0}`), since word order differs between languages.
- **Counts:** `.Plural(n)`, never `n == 1 ? … : …`.
- **Lists:** `items.JoinAnd()` ("2, 3 and 5").
- **Bold or a link mid-sentence:** `Strings.X.Html(TextExtensions.Strong(time))`. It encodes the text and any plain
  arguments, and passes `MarkupString` arguments through as they are.
- **A capital at the start:** `.Capitalise()` (`Format.Ago` is lower case, for use mid-sentence).
- **Numbers and dates** format with the current culture (`ToString("0")`, `{0:P0}`, `Format.Date`). Keep
  `CultureInfo.InvariantCulture` for anything stored or exported.
- **JavaScript has no text of its own.** C# passes it in: `charts.js` gets `setText` (`ChartBase`), `link.js` gets the
  device-name words in `init`, and `score.js` throws codes (`score:load`) that `ScoreImport.Problem` turns into text.
- **Static catalogs** (effort levels, colour slots, click sounds, hotkeys) work out their labels when read, not when
  built, so they're always in the running language.

## How the language is chosen

1. `AppSettings.Language` holds the user's choice (Settings > Language), or null for the device's language.
2. The boot script in `index.html` reads it from IndexedDB before Blazor starts (`autostart="false"`). Then
   `templingCulture` picks the language: the saved one if the app has it (`templingLanguages`), else the first of the
   browser's languages it has, else English. It uses the browser's own tag for that language, so en-NZ and de-AT keep
   their region's formats. If IndexedDB hasn't answered after 2 seconds, it goes ahead without the saved choice.
3. It calls `Blazor.start({ applicationCulture })` with that culture. **The .NET culture can't change after this:**
   Blazor only downloads the date and number data for the culture it starts in, and stops the app if `Program` switches
   to another. So the choice is made here, never in C#, and changing the language saves it and reloads the app.
4. `App.razor` calls `Languages.Loaded()` before anything is drawn. Blazor loads the translation (a satellite assembly)
   only once `Program` has run, and a string read before then makes the `ResourceManager` remember there isn't one.
5. `MainLayout` sets `<html lang>` and the error panel's text (`templingLocalise` in `index.html`).

The loading screen in `index.html` ("Practice tracker", the progress percentage) shows before any of this runs, so it
stays English. `BootScreen.razor`, which takes over once .NET has started, is translated.

## MudBlazor's own text

MudBlazor has text of its own: pagination buttons, a field's clear button, a chip's close button. `AppMudLocalizer`
looks each of these up as `Mud_` + MudBlazor's key, e.g. `Mud_MudPagination_NextPage`. The English file has none of
them, so MudBlazor uses its built-in English. A translation adds the ones Templing's screens show, such as:

| Key | English |
| --- | --- |
| `Mud_MudPagination_FirstPage`, `_PreviousPage`, `_NextPage`, `_LastPage`, `_CurrentPage`, `_PageIndex` | Pager buttons |
| `Mud_MudInput_Clear`, `Mud_MudInput_Increment`, `Mud_MudInput_Decrement` | A field's clear and ± buttons |
| `Mud_MudChip_Close`, `Mud_MudAlert_Close`, `Mud_MudSnackbar_Close`, `Mud_MudDialog_Close` | Close buttons |
| `Mud_MudSelect_SelectAll` | A multi-select's "Select all" |

MudBlazor's [`LanguageResource.resx`](https://github.com/MudBlazor/MudBlazor/blob/dev/src/MudBlazor/Resources/LanguageResource.resx)
has the full list and its English. The [MudBlazor.Translations](https://github.com/MudBlazor/Translations) project has
translations to copy from.
