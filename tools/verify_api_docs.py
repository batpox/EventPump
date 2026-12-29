"""Verify consumer-facing XML documentation and its NuGet packaging."""
from pathlib import Path
import xml.etree.ElementTree as ET
import zipfile

root = Path(__file__).resolve().parents[1]
documentation = root / 'source/EventPump/bin/Release/net10.0/EventPump.xml'
members = {member.attrib['name']: member for member in ET.parse(documentation).findall('members/member')}
for name, member in members.items():
    summary = member.find('summary')
    assert summary is not None and ''.join(summary.itertext()).strip(), f'Missing summary: {name}'

records = {
    'EventMessage': ['Id', 'Timestamp', 'Name', 'PayloadJson', 'Publisher'],
    'EventPumpError': ['Timestamp', 'Operation', 'Message'],
    'SubscriberRegistration': ['ClientId', 'Process', 'Patterns', 'LastSeenUtc', 'IsActive'],
}
for record, properties in records.items():
    for property_name in properties:
        name = f'P:EventPumpCore.{record}.{property_name}'
        assert name in members, f'Missing generated property documentation: {name}'

package = next((root / 'artifacts/packages').glob('EventPump.*.nupkg'))
with zipfile.ZipFile(package) as archive:
    assert archive.read('lib/net10.0/EventPump.xml') == documentation.read_bytes(), 'NuGet XML differs from build output'
print(f'Verified {len(members)} XML summaries, record properties, and packaged IntelliSense documentation.')
