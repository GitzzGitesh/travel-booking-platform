/**
 * How customers reach Ahlan Trips, in one place: the footer and the help page both show these, so they never diverge.
 * The static 500 page (public/errors/500.html) cannot import them and repeats the email and WhatsApp numbers by hand.
 */
export const contactChannels = {
  email: 'info@ahlan-trips.com',
  whatsApp: [
    { label: '+216 27 764 593', href: 'https://wa.me/21627764593' },
    { label: '+216 27 764 649', href: 'https://wa.me/21627764649' },
  ],
  contactPage: { name: 'Contact', href: 'https://ahlan-trips.com/contact' },
  headOffice: ['Immeuble Nour City, B1-4, Centre Urbain Nord,', 'Tunis 1082, Tunisia'],
} as const;
