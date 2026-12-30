# Envoy-fixtures

`production_d8_3_6022.json` is een **opname** van `/production.json` van een
echte Envoy (firmware D8.3.6022, meters uitgeschakeld; 's nachts, dus `wNow` 0).
Er staan geen serienummers in. Op deze Envoy geeft `/api/v1/production` overal 0;
de stand komt daarom uit het item `type=inverters`.

De overige bestanden zijn **synthetisch**: opgebouwd volgens het publiek
gedocumenteerde formaat van de lokale Envoy-API (firmware D7/D8).

De JWT in `jwt.txt` is zelfgemaakt met een nep-handtekening; alleen de
payload (`exp`, `aud`) wordt gelezen.
