# Open.Contracts

A release contains the plain .NET classes for one set of Avro contracts. Reference the package to work with `Open.Contracts.InvoiceCreated` and `Open.Contracts.PaymentRecorded`. Each type has public properties and a parameterless constructor.

The assembly embeds the exact UTF-8 schema for each type under `<qualified type name>.avsc`. An adapter can load a schema with `typeof(InvoiceCreated).Assembly.GetManifestResourceStream("Open.Contracts.InvoiceCreated.avsc")`. Only a component that encodes or decodes Avro needs a serialization library.

See the [Open repository](https://github.com/CONIAZM1/Open) for the binary console/API example, package feed configuration and release procedure.
