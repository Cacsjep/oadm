import { offline } from './offline.mjs';

// What the community look (src/community, a copy from ax-library's design folder) shows on oadm.app: the sections
// of the bottom tab bar, the note in the bottom-left corner and the footer line. Imprint and privacy are
// Blickholm's; oadm.app keeps no text of its own for them.
export default {
	// The offline help in the client has no tab bar: its pages are the docs only.
	tabs: offline ? [] : [
		{ label: 'Home', href: '/', match: ['/'] },
		{ label: 'Docs', href: '/start/install/', match: ['/start/', '/devices/', '/sites/', '/tasks/', '/tools/', '/admin/', '/dev/', '/api/', '/project/'] },
		{ label: 'Support', href: '/#support' },
		{ label: 'GitHub', href: 'https://github.com/Cacsjep/oadm' },
	],
	note: 'Independent open-source project · not affiliated with Axis Communications AB',
	footer:
		'An open-source project powered by <a href="https://blickholm.com">Blickholm GmbH</a> · <a href="https://blickholm.com/imprint">Imprint</a> · <a href="https://blickholm.com/privacy">Privacy</a>',
};
