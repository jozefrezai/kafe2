# Appearance manager final-save fence, no-DB permanent probe

From repository root, run:

```text
dotnet run -c Release --project tests/step4-appearance-fence/Kafe2.AppearanceFenceProbe.csproj
python tests/step4-appearance-fence/source_order.py
```

The console probe reflects actual compiled Web helpers, tests exact actor, expiry and grant decision with a synthetic clock and callbacks, and inspects actual EF SQL translation on a closed context. The source-order check verifies authorization/read/row update/audit/reauth/expiry/commit ordering, the unchanged response after commit and shared save/reset route. No actual provider, credentials, SQL connection, authentication or DML. Real scoped SQL concurrency and rollback acceptance are separate required stage tests, not inferred from these local probes. Use project-reference mode; optional PublishedRoot can test an independently reviewed exact publish instead.
