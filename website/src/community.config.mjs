import { offline } from './offline.mjs';

// What the community look (src/community, a copy from ax-library's design folder) shows on oadm.app: the main links
// of the header, the sections of the bottom tab bar, the GitHub issues of Community Support, the note in the
// bottom-left corner and the footer line. Imprint and privacy are
// Blickholm's; oadm.app keeps no text of its own for them.
export default {
	// The offline help in the client has no header links either.
	links: offline ? [] : [
		{ label: 'Docs', href: '/start/install/', match: ['/start/', '/devices/', '/sites/', '/tasks/', '/admin/', '/project/faq/', '/project/license/', '/project/security/'] },
		{ label: 'Plugins', href: '/tools/overview/', match: ['/tools/'] },
		{ label: 'Developers', href: '/dev/overview/', match: ['/dev/', '/api/'] },
		{ label: 'Changelog', href: '/project/changelog/', match: ['/project/changelog/'] },
	],
	// The offline help in the client has no tab bar: its pages are the docs only.
	tabs: offline ? [] : [
		{ label: 'Home', href: '/', match: ['/'] },
		{ label: 'Docs', href: '/start/install/', match: ['/start/', '/devices/', '/sites/', '/tasks/', '/tools/', '/admin/', '/dev/', '/api/', '/project/'] },
		// The support buttons under the Download button of the start page.
		{ label: 'Support', href: '/#support' },
		{ label: 'GitHub', href: 'https://github.com/Cacsjep/oadm' },
	],
	issues: 'https://github.com/Cacsjep/oadm/issues',
	// Two lines in the bottom-left corner; one line under the page on narrow screens.
	note: 'Independent open-source project. Not affiliated with or endorsed by Axis Communications AB.\nAXIS is a trademark of Axis AB.',
	footer:
		'An open-source project powered by <a href="https://blickholm.com">Blickholm GmbH</a> · <a href="https://blickholm.com/imprint">Imprint</a> · <a href="https://blickholm.com/privacy">Privacy</a>',
};
