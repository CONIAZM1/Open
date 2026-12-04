# SafetyNational.Pathfinders.Avro.Contracts

A release contains the plain .NET classes for one set of Avro contracts. Reference the package to work with `SafetyNational.Pathfinders.Avro.Contracts.InvoiceCreated` and `SafetyNational.Pathfinders.Avro.Contracts.PaymentRecorded`. Each type has public properties and a parameterless constructor.

The assembly embeds the exact UTF-8 schema for each type under `<qualified type name>.avsc`. An adapter can load a schema with `typeof(InvoiceCreated).Assembly.GetManifestResourceStream("SafetyNational.Pathfinders.Avro.Contracts.InvoiceCreated.avsc")`. Only a component that encodes or decodes Avro needs a serialization library.

See the [SafetyNational.Pathfinders.Avro repository](https://github.com/CONIAZM1/SafetyNational.Pathfinders.Avro) for the binary console/API example, package feed configuration and release procedure.
