import { offline } from './offline.mjs';

// What the community look (src/community, a copy from ax-library's design folder) shows on oadm.app: the main links of
// the header, Download and GitHub, the start page (its numbers, sections and closing band), the footer's columns and
// the trademark line. Imprint and privacy are Blickholm's; oadm.app keeps no text of its own for them.
export default {
	name: 'OADM',
	repo: 'Cacsjep/oadm',
	// The offline help in the client has no header links and no links to GitHub or YouTube.
	links: offline ? [] : [
		{ label: 'Docs', href: '/start/install/', match: ['/start/', '/devices/', '/sites/', '/tasks/', '/admin/', '/project/faq/', '/project/license/', '/project/security/'] },
		{ label: 'Plugins', href: '/tools/overview/', match: ['/tools/'] },
		{ label: 'Developers', href: '/dev/overview/', match: ['/dev/', '/api/'] },
		{ label: 'Changelog', href: '/project/changelog/', match: ['/project/changelog/'] },
	],
	// Download opens the download dialog of the start page (src/components/Downloads.astro); from another page it goes
	// there first.
	download: offline ? null : '/#download',
	downloadDialog: true,
	github: offline ? null : 'https://github.com/Cacsjep/oadm',
	youtube: offline ? null : 'https://www.youtube.com/@blickholm',
	issues: 'https://github.com/Cacsjep/oadm/issues',
	// Enterprise Support: OADM's SLA on blickholm.com.
	enterprise: 'https://blickholm.com/products/oadm-sla',
	license: 'Apache-2.0',
	// The security scan the start page dates: the last successful run of this workflow on main.
	scan: '.github/workflows/codeql.yml',
	// The dependency check the start page dates: the last successful run of this workflow on main.
	deps: '.github/workflows/dependencies.yml',
	about: 'Open AXIS Device Management. Free and open source for Windows, Linux and macOS.',
	// The numbers the start page shows until the browser has read GitHub's (curl of the GitHub API, 2026-12-12).
	stats: { total: 2967, version: '5.5.2', stars: 7 },
	requirements: 'Windows, Linux and macOS · every plugin free',
	note: 'Independent open-source project. Not affiliated with or endorsed by Axis Communications AB. AXIS is a trademark of Axis AB.',
	// The start page: sections in this order, the entries of each in natural order.
	sections: [
		{
			name: 'Device fleet',
			icon: 'fleet',
			text: 'Check, set up and change many AXIS devices at once.',
			items: [
				{ name: 'Compliance', href: '/devices/compliance/', text: 'Which devices need attention: unreachable, wrong login, certificate, AXIS OS, apps, configuration.' },
				{ name: 'Provisioning', href: '/tools/provisioning/', text: 'Every factory-new device OADM finds gets its password, address and settings by itself.' },
				{ name: 'Text overlays', href: '/tasks/text-overlays/', text: 'Date, time or device name on hundreds of devices at once, or copied from one device.' },
				{ name: 'VAPIX Commander', href: '/tools/vapix-commander/', text: 'Any VAPIX command, rolled out to hundreds of devices.' },
				{ name: 'Action Rule Editor', href: '/tools/action-rule-editor/', text: 'The action rules of hundreds of devices changed in one step, with undo.' },
				{ name: 'Hardening scan', href: '/tools/hardening-scan/', text: 'Every device against the AXIS OS Hardening Guide.' },
				{ name: 'VPN Fleet', href: '/tools/vpn-fleet/', text: 'The VPN apps of your devices: connected or not, set up, installed and upgraded from GitHub.' },
				{ name: 'Web View', href: '/tools/web-view/', text: 'The web interface of every device in tabs, already logged in. Set up apps like Object Analytics on many devices, one tab after the other.' },
			],
		},
		{
			name: 'Network services',
			icon: 'network',
			text: 'Servers OADM runs for your devices: time, addresses, certificates and network access.',
			items: [
				{ name: 'NTP server', href: '/tools/ntp-server/', text: 'The time for every device, from this server.' },
				{ name: 'DHCP server', href: '/tools/dhcp-server/', text: 'Addresses for sites without infrastructure. New Axis devices add themselves.' },
				{ name: 'EST server', href: '/tools/est-server/', text: 'Devices get their certificates from OADM and renew them by themselves.' },
				{ name: '802.1X server', href: '/tools/radius-server/', text: 'Only your devices get onto the network: the switch ports ask OADM.' },
			],
		},
		{
			name: 'Events and live data',
			icon: 'bolt',
			text: 'React to what devices report, and watch it live.',
			items: [
				{ name: 'Event rules', href: '/tools/event-rules/', text: 'Switch a relay, send an email or a command when something happens.' },
				{ name: 'Device triggers', href: '/tools/device-triggers/', text: 'Any event of your devices in event rules.' },
				{ name: 'Metadata Monitor', href: '/tools/metadata-monitor/', text: 'The events a device sends, live.' },
				{ name: 'I/O Monitor', href: '/tools/io-monitor/', text: 'The inputs and outputs of a device, live.' },
				{ name: 'Dashboards', href: '/tools/dashboards/', text: 'Live values of your device triggers next to live video: temperatures, counts, plates, inputs on or off.' },
				{ name: 'License Plate Center', href: '/tools/license-plate-center/', text: 'One plate list with tags for every device with License Plate Verifier, every read live, events to open the gate.' },
			],
		},
		{
			name: 'Video and storage',
			icon: 'video',
			text: 'Images, live video and the SD cards of your devices.',
			items: [
				{ name: 'Image Health Dashboard', href: '/tools/image-health-dashboard/', text: 'Blur, blocked or redirected views of every device.' },
				{ name: 'Snapshot report', href: '/tools/snapshot-report/', text: 'Every device at a glance, a PDF for the customer.' },
				{ name: 'Live View', href: '/tools/live-view/', text: 'Several devices at once in saved views, like a video wall. Drag devices in, save, open in tabs.' },
				{ name: 'Edge Recording Export', href: '/tools/edge-recording-export/', text: 'The recordings on the SD cards of many devices, downloaded to your computer.' },
				{ name: 'Edge storage', href: '/tools/edge-storage/', text: 'The SD card of every device: full, worn or broken. Format, check or encrypt many at once.' },
			],
		},
		{
			name: 'Optional plugins',
			icon: 'puzzle',
			text: 'Separate downloads, installed on the Plugins page of OADM.',
			items: [
				{ name: 'Text recognition', href: '/tools/text-recognition/', text: 'Container numbers, labels and other text read from the live video.' },
				{ name: 'Vision Center', href: '/tools/vision-center/', text: 'Your own detection models on the devices: count objects in areas or over lines for the event rules.' },
			],
		},
	],
	columns: [
		{ title: 'Product', links: [{ label: 'Changelog', href: '/project/changelog/' }, { label: 'Install', href: '/start/install/' }] },
		{
			title: 'Documentation',
			links: [
				{ label: 'Get started', href: '/start/first-start/' },
				{ label: 'Add devices', href: '/devices/add/' },
				{ label: 'Plugins', href: '/tools/overview/' },
				{ label: 'Users and roles', href: '/admin/users/' },
			],
		},
		{
			title: 'Developers',
			links: [
				{ label: 'Write a plugin', href: '/dev/overview/' },
				{ label: 'Build a plugin with AI', href: '/dev/ai-plugins/' },
				{ label: 'Build from source', href: '/dev/build/' },
				{ label: 'Source code', href: 'https://github.com/Cacsjep/oadm' },
			],
		},
		{
			title: 'Community',
			links: [
				{ label: 'GitHub', href: 'https://github.com/Cacsjep/oadm' },
				{ label: 'YouTube', href: 'https://www.youtube.com/@blickholm' },
				{ label: 'Community Support', href: 'https://github.com/Cacsjep/oadm/issues' },
				{ label: 'Enterprise Support', href: 'https://blickholm.com/products/oadm-sla' },
			],
		},
	],
};
