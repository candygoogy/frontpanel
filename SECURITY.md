# Reporting a security issue

Use **Security** → **Report a vulnerability** on the GitHub repository when available. If the private form is unavailable, open an issue asking only for a private contact. Keep vulnerability details, proof files and logs out of public issues and pull requests.

In private, include the affected version, Windows version, whether you used Studio or an exported app, the steps to reproduce with harmless inputs, and the behavior you expected. Redact personal paths and credentials.

## Running tools and sharing designs

- Importing a command parses it. Running a command starts a local executable with your account's permissions. Check the executable, arguments and destination paths before running a shared design or queue.
- Review exported source before building it. Treat an exported ZIP like any other executable from its publisher.
- Remove secrets **before** pasting a command. Literal arguments and defaults can appear in recovery data, saved designs and exported apps. Review command output and screenshots before sharing them.
- Studio keeps recent designs, recovery data, profiles and local selections under `%LOCALAPPDATA%\Frontpanel` by default. Exported apps remember tool selections in its `Apps` subdirectory. A fully qualified `FRONTPANEL_DATA_HOME` overrides this location. A portable ZIP still uses local settings.
- Exported apps contain their own copy of the runtime code. Re-export and redistribute them to pick up Studio fixes. If you maintain edited source, review the changes before merging them.
