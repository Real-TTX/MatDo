# MatDo.Domain

The domain of [MatDo](https://github.com/Real-TTX/MatDo), once for every app of the family:

- `MatDo.Domain.Parsing` – `QuickAddParser` (one line of German or English → a task), `Recurrence` (the rules of repeating tasks), `KeywordKind`
- `MatDo.Domain.Texts` – `Dates` (dates in words), `Text` and `Languages` (the texts of the domain, German and English)
- `MatDo.Domain.Records` – the records of the format (`TaskProject`, `TaskLabel`, `TaskItem`, `ListSettings`: a folder list, the items of MatCloud's
  general sync, the bodies of MatDo's app API), `RecordFormat` (their JSON, source-generated) and `TaskRules` (check-off, reopen – as MatDo's server –,
  the merge per field)
- `MatDo.Domain.Calendar` – `ProjectCalendar` (the calendar of a project: a month or a week, the later dates of a repeating task, the days with their tasks)

Pure and trimmable: no files, no clock, no database, no reflection. Who takes it: MatDo's server (a project reference), MatDo Desktop
([MatDoDesktop](https://github.com/Real-TTX/MatDoDesktop)) and MatCloud's module `do` (the NuGet package from GitHub Packages). The Swift port in MatDo for
iOS ([MatDoMobile](https://github.com/Real-TTX/MatDoMobile)) passes the same fixtures (`Fixtures/*.json`: quick add, repetitions, calendar, the rules of tasks; the Swift package `MatDoFixtures` of this
repository's `Package.swift`). The rules: MatDesign `docs/DOMAIN-PACKAGES.md`.
