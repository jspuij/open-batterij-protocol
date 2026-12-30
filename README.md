# Open Batterij Protocol (OBP)

Documentatie: **https://jspuij.github.io/open-batterij-protocol/**

OBP is een open standaard met referentie-implementaties. Huishoudens met een thuisbatterij kunnen er meetdata mee aanleveren waarop een energieleverancier een verdedigbare correctie kan baseren: voor netstroom die via de batterij weer wordt teruggeleverd en daardoor te veel belast wordt. De specificatie is een concept (v0.1).

## Inhoud

| Map | Wat |
|---|---|
| `docs/`, `mkdocs.yml` | De documentatiesite (MkDocs Material) |
| `node/` | Het knooppunt: .NET 10-dienst die records ontvangt, controleert en alleen toevoegend bewaart |
| `testvectors/` | Gedeelde testvectoren voor alle implementaties |

De firmware voor het meetkastje en de Home Assistant-integratie zijn nog niet gepubliceerd.

## Knooppunt bouwen en testen

```sh
cd node
dotnet test
dotnet publish src/Obp.Node -c Release -r linux-x64 --self-contained -o publish
```

Zie [Installatie](https://jspuij.github.io/open-batterij-protocol/knooppunt/installatie/).

## Documentatie lokaal bekijken

```sh
pip install "mkdocs-material==9.*"
mkdocs serve
```

## Licentie

MIT, zie [LICENSE](LICENSE).
