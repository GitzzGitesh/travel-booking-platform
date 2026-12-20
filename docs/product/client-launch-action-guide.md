# Launching your online travel platform in Tunisia

**What we need from you, and how to get it done**

Prepared: 12 October 2026

## How to read this document

Your platform is already built and working in a test setup: customers can search flights, choose an offer, enter travellers, pay and get a booking. Today it runs on **simulated** airline and payment systems.

To go live, a few things must come from **you**, your bank, Amadeus, your lawyer or your accountant. Software alone can't provide them. We call these "blockers".

For each blocker this document explains:

- **What it is**, in plain words
- **Why it matters**
- **The options**, and **what we recommend**
- **What you need to do**, step by step
- **Questions for you.** Please answer these. They are collected again in the **answer sheet** at the end.

While you work on these, we keep building everything that does not depend on them, so no time is lost.

> **Important:** this document is a practical guide, not legal advice. Points about Tunisian law must be confirmed by your lawyer before anything is filed or published.

## Summary at a glance

| # | Blocker | Who | Status | Needed by |
|---|---|---|---|---|
| 1 | Amadeus connection | You + Amadeus Tunisie | In progress (you are requesting it) | Start now |
| 2 | Online payment gateway | You + your bank | In progress (you are requesting it) | Start now |
| 3 | Where the platform is hosted | You + your lawyer | Recommendation ready | 6 November 2026 |
| 4 | Personal data filings (INPDP) | You + your lawyer | Not started | File by 27 November 2026 |
| 5 | Children travelling | Your lawyer | Not started | Before the pilot |
| 6 | Legal pages and Ministry notification | You + your lawyer | Not started | Before the pilot |
| 7 | Cancellation and refund policy | You + your lawyer | Not started | January 2027 |
| 8 | Service fees, invoices and tax | You + your accountant | Not started | January 2027 |
| 9 | Security audit | You + your lawyer | Not started | Before the pilot |
| 10 | Email sending domain | You (IT/DNS) | Not started | December 2026 |
| 11 | Customer sign-in accounts | You + us | Waiting for blocker 3 | December 2026 |
| 12 | Support and operations team | You | Not started | Before the pilot |
| 13 | Launch choices (scope, languages, pilot size) | You (confirm) | Our suggestions ready | 23 October 2026 |

**Already confirmed by you:** your company is a licensed travel agency **with IATA accreditation**. This is very good news. You can sell tickets and **issue them yourselves** through Amadeus, without going through another agency.

## Blocker 1: Amadeus connection (flights)

**What it is.** Amadeus is the system that gives us flight availability and prices and lets us create bookings and issue tickets. The platform needs an official connection (an "API") to it.

**Why it matters.** Without it, no real flight can be searched or sold. This is the item most likely to delay the launch, because Amadeus contracts and testing can take **2 to 4 months**.

**What we recommend.** Ask Amadeus Tunisie for **Amadeus Enterprise web services** linked to your existing Amadeus office. Do **not** use "Amadeus Self-Service" (the free developer portal): it is reported closed, and it never allowed bookings from Tunisia.

**What you need to do:**

1. Contact your Amadeus Tunisie account manager this week.
2. Ask for web-service (API) access for online sales on your website, using your office ID.
3. Send them the questions below, and forward their written answers to us.
4. Ask for **test access** as early as possible. We can start connecting before the contract is final.

**Questions to ask Amadeus:**

- Which services are included: flight search, pricing, booking (PNR) creation, booking retrieval, cancellation, **ticket issuance**, ticket void and refund?
- When can we get **test environment** access? What is the certification process before going live, and how long does it take?
- Can we store **our own booking reference** in the Amadeus booking, and find a booking with it? (This protects customers if a connection fails mid-booking.)
- How are ticketing time limits and schedule changes reported to us?
- What are the costs (setup fee, per booking or per segment, monthly), and the contract length?

**Questions for you:**

- **Q1.** Who is your contact at Amadeus Tunisie, and when did you send the request?
- **Q2.** What is your Amadeus office ID? (Not a password. Never send passwords by email.)

## Blocker 2: Online payment gateway

**What it is.** The service that lets customers pay by card on your website. Customers type their card on the **gateway's own secure page**, so card numbers never pass through your systems.

**Why it matters.** Without it, no money can be collected. International services like Stripe don't serve Tunisian companies, and Tunisian customers pay in dinars, so this must be a **Tunisian gateway** working with your bank.

**Options:**

| Option | Notes |
|---|---|
| **ClicToPay** (Société Monétique Tunisie, through your bank) | The historic Tunisian solution; most banks offer it |
| **Flouci** | Modern online documentation; supports holding an amount and capturing it later |
| **Konnect, Paymee** | Other Tunisian payment providers; check that they meet the needs below |

**What we recommend.** Use the gateway your bank supports best, **provided** it can do the things listed below. The most important one: **reserve the amount first, and take the money only when the ticket is issued.** If a booking fails, the customer is never charged.

**What you need to do:**

1. Ask your bank which online gateway it offers to travel agencies.
2. Send the questions below to the gateway, and forward the written answers to us.
3. Request **test (sandbox) access** now. We can build and test before the contract is signed.
4. Prepare the company documents the gateway will ask for (company registration, licence, bank details).

**Questions to ask the gateway:**

- Can you **reserve (pre-authorise)** an amount and **capture** it later? How many days does a reservation last? Can a reservation be **cancelled**?
- Is there an API for **refunds**, full and partial?
- Do you send **secure (signed) notifications** to our server, and can we **check a payment's status** with our own order reference?
- Do you reject a **duplicate** payment for the same order reference?
- Do you provide a **hosted payment page** with **3-D Secure**, and amounts in dinars with 3 decimals?
- When can we get test access? What documents do you need, and how long until go-live? What reports do you provide for settlement?

**Questions for you:**

- **Q3.** Which bank does your agency use, and which gateway has it proposed?
- **Q4.** Besides cards, do you want other payment methods at launch (for example e-Dinar)? *Our suggestion: cards only for the pilot.*

## Blocker 3: Where the platform is hosted

**What it is.** The servers where the website and its database run.

**Facts:**

- Microsoft Azure (the cloud we built for) has **no data centre in Tunisia**. The closest are in **Paris, Milan and Madrid**.
- Under Tunisian law (Law 2004-63), storing personal data **abroad** counts as a "transfer abroad" and needs **INPDP authorisation**.
- **You need this authorisation in every case anyway.** To book a flight, passenger names must be sent to Amadeus (in Germany) and to foreign airlines. So hosting in Europe adds one more name to the same request; it isn't a separate problem.
- The law (article 22) also requires that companies processing data for you be Tunisian. **Only your lawyer can say** whether this prevents using Microsoft.
- In our review, the main Tunisian online agencies seem to use foreign providers too, with European hosting and content networks. That shows it's common practice, but it doesn't prove they hold the authorisation.

**Options:**

| Option | Advantages | Disadvantages |
|---|---|---|
| **A. Microsoft Azure, Paris** *(recommended)* | Ready for our platform; automatic backups, security updates and protection of secrets; lower running effort and cost of operations | Needs the INPDP transfer authorisation (needed anyway) and your lawyer's approval on article 22 |
| **B. A Tunisian data centre** (for example Orange Tunisie with Focus, EO Data Center, Tunisie Telecom, Ooredoo) | Data stays in Tunisia | More work to operate (database, backups, security updates); the Amadeus transfer authorisation is still needed |

Either way, the platform can move later. We keep it portable.

**What you need to do:**

1. **This week:** ask your lawyer, in writing, the two legal questions below.
2. **If the answer allows Azure:** we go with option A.
3. **If not, or unclear:** ask two Tunisian hosts for a quote. We'll give you the exact technical list (servers, database, backups, security certificate, firewall, 99.9% availability).
4. **By 6 November 2026:** confirm your choice to us.

**Questions for your lawyer:**

- Does article 22 of Law 2004-63 allow a foreign cloud provider (Microsoft, data stored in France) to process data for our Tunisian agency, with contractual safeguards?
- Can **one** transfer-abroad request cover hosting, Amadeus, airlines, the email service and the sign-in service?

**Question for you:**

- **Q5.** Do you agree with option A (Azure, Paris), subject to your lawyer's answer?

## Blocker 4: Personal data filings with the INPDP

**What it is.** The INPDP (Instance Nationale de Protection des Données Personnelles) supervises personal data in Tunisia. Before launch, your agency must make **two filings**:

1. A **declaration** of how you process customer data (Law 2004-63, article 7). It's accepted if the INPDP doesn't object within one month.
2. An **authorisation request to transfer data abroad** (articles 50 to 52). **Important: if the INPDP doesn't answer within one month, the answer is "no".** You must follow it up.

**Why it matters.** Processing or transferring data without these can lead to fines and criminal penalties, and the pilot can't open without them.

**What we have done for you.** We've prepared a **draft processing inventory**: what data the platform collects, why, how long it's kept, who receives it, in which countries, and how it's protected. Your lawyer can use it directly to fill the forms. We'll send it with this document.

**What you need to do:**

| Step | Who | What | By |
|---|---|---|---|
| 1 | You | Appoint a Tunisian data protection lawyer, and name one person in your agency responsible for privacy | 16 October 2026 |
| 2 | You + lawyer | Review our draft inventory and complete the missing names (payment gateway, hosting, contacts) | 6 November 2026 |
| 3 | You | Download the forms from the INPDP website (inpdp.tn, section "Formulaires"): the **declaration** and the **authorisation de transfert de données à l'étranger** | 6 November 2026 |
| 4 | You + lawyer | File both together, with the documents listed below. **Keep the receipt.** | **27 November 2026** |
| 5 | You | Follow up in writing **before day 30**, since silence means refusal | Late December 2026 |
| 6 | You | File again whenever a new partner receives data (for example a hotel supplier later) | Ongoing |

**Documents usually needed** (your lawyer will confirm): company registration and licence; identity of your legal representative; our processing inventory; the privacy notice and consent text shown to customers (we'll draft them with your lawyer); the data-protection terms of Microsoft, Amadeus and the email provider; a short description of security measures (we'll provide it).

**Questions for you:**

- **Q6.** Who is your lawyer for this, and who in your agency will be responsible for privacy?
- **Q7.** Has your agency already filed any INPDP declaration (for example for your offices or existing website)? If yes, please send us a copy.

## Blocker 5: Children travelling

**What it is.** The law (article 28), as written, requires both parental consent **and** a family judge's authorisation to process a child's personal data. Flights for children and infants need their names and dates of birth.

**What we recommend.** Until your lawyer confirms a practical solution, the pilot sells to **adults only**. Families can still book through your agency as today.

**Question for your lawyer:** how can an online travel agency lawfully book flights for children and infants under article 28?

- **Q8.** Do you agree to an adults-only pilot until this is answered?

## Blocker 6: Legal pages and Ministry notification

**What it is.** Online travel sales rules (the 2007 order on online travel agencies, and Law 2000-83 on e-commerce) require the website to show:

- your company identity, licence category and number, and contact details;
- prices, including how long they stay valid;
- payment methods, cancellation and refund conditions, and the right of withdrawal;
- the contract languages.

They also require you to **notify the Ministry of Tourism** before launch.

**What you need to do:**

1. Send us your company details (below).
2. Your lawyer writes the terms of sale, privacy notice and legal notice (in French and Arabic). We'll provide a structure.
3. Your lawyer confirms the Ministry notification procedure, and you send it before launch.

**Questions for you:**

- **Q9.** Company name, address, tax ID, licence **category (A or B)** and licence number, IATA number, customer phone and email.
- **Q10.** Who will write the legal texts: your lawyer, or should we prepare first drafts for your lawyer to review?

## Blocker 7: Cancellation, refund and withdrawal policy

**What it is.** Tunisian e-commerce law gives customers a **right of withdrawal** (10 working days). How this applies to **non-refundable airline tickets** is not clear in the law.

**What we recommend.** Until your lawyer answers, the platform follows the **airline's fare rules**, with an agency cancellation fee of **zero**. Both are adjustable later without new development.

**Question for your lawyer:** how does the right of withdrawal apply to non-refundable flight tickets sold online?

- **Q11.** Do you want to charge an agency fee for cancellations or changes? If yes, how much?

## Blocker 8: Service fees, invoices and tax

**What it is.** Since 1 January 2026, many companies in Tunisia must issue **electronic invoices** through TTN ("El Fatoora"). VAT on agency service fees and the stamp duty on invoices must also be confirmed.

**What we recommend.** The platform will support a **service fee per booking**, shown separately to the customer, but set to **zero** until your accountant confirms the tax treatment.

**Questions for your accountant:**

- Must our online service-fee invoices go through TTN El Fatoora?
- What VAT rate applies to our service fees? Does stamp duty apply?

**Questions for you:**

- **Q12.** Do you want a service fee or markup on flights? Fixed amount or percentage? Different by route?
- **Q13.** Who is your accountant or tax adviser?

## Blocker 9: Security audit

**What it is.** Tunisian rules (the 2007 online travel order, and the 2023 cybersecurity decree-law) may require a **periodic IT security audit** by a certified auditor.

**What you need to do:**

1. Ask your lawyer whether your agency must have this audit.
2. If yes, book an auditor certified by the national cybersecurity agency (ANCS) for about **one month before launch**. We'll fix any findings.

- **Q14.** Has your agency done an ANCS security audit before?

## Blocker 10: Email sending domain

**What it is.** Booking confirmations, tickets and refund notices are emailed from your domain. To avoid ending up in spam, your domain needs a few technical settings (called SPF, DKIM and DMARC).

**What you need to do:** give us the domain to use, and ask whoever manages your domain to add the settings we'll send (about 15 minutes of work).

- **Q15.** Which domain will the website use, and which address should emails come from (for example `reservations@youragency.tn`)? Who manages your domain settings?

## Blocker 11: Customer sign-in accounts

**What it is.** Customers create an account to book and to see their trips. We use Microsoft's secure sign-in service (Entra External ID), with French and Arabic pages.

**What you need to do:** once hosting is decided (blocker 3), create a Microsoft account for your company. We'll guide you step by step. This service is also listed in the INPDP filing.

- **Q16.** Does your agency already have a Microsoft 365 or Azure account?

## Blocker 12: Support and operations team

**What it is.** Real bookings sometimes need a human: a schedule change, a refund, a failed payment. The platform includes an operations dashboard for your staff, but **someone must own these tasks**.

- **Q17.** Who will handle booking problems, refunds and customer questions? What are your support hours? Which channels will you offer (email, phone, WhatsApp)?
- **Q18.** Which staff members need access to the operations dashboard, and with what role (operations, finance, management)?

## Blocker 13: Launch choices (please confirm or change)

These are our suggestions. You can change any of them.

| Topic | Our suggestion |
|---|---|
| Products at launch | **Flights only**. Hotels come after the pilot |
| Languages | **French** (main), **Arabic**, English |
| Currency | Tunisian dinar (TND) |
| Pilot | **Invite-only**, about 20 to 50 bookings per week, then open to the public |
| Payment | Cards only for the pilot |
| Passengers | Adults only until blocker 5 is answered; up to 9 per booking |
| Availability target | 99.9%, with backups so that at most 5 minutes of data could be lost, and recovery within 4 hours |
| Dashboard figures | Bookings, revenue, margin, failed bookings, refunds |

- **Q19.** Do you agree with these choices? If not, what would you change?
- **Q20.** Is there a target date for a first demonstration, or for the launch?

## What happens next

**While you work on the blockers, we're building:**

1. The payment flow for Tunisian gateways (redirect to the gateway's secure page and back).
2. Ticket issuance, with the customer charged only once the ticket is issued.
3. Safety tools for your operations team.
4. Service fees and a clear price breakdown.
5. French and Arabic versions of the website.
6. The hosting setup, once you've chosen (blocker 3).

**Indicative timeline** (it depends mostly on Amadeus and the payment gateway):

| When | Milestone |
|---|---|
| October 2026 | Requests sent to Amadeus, bank/gateway and lawyer; launch choices confirmed |
| November 2026 | Hosting chosen; INPDP filings submitted (by 27 November) |
| December 2026 to March 2027 | Test connections to Amadeus and the gateway; legal texts written |
| Spring 2027 | Amadeus certification; security audit |
| **Summer 2027** | **Invite-only pilot (flights)** |
| Autumn 2027 | Public launch |

## Answer sheet

Please reply with the number and your answer. "Not known yet" is a fine answer; it tells us where to wait.

| # | Question | Your answer |
|---|---|---|
| Q1 | Amadeus Tunisie contact and request date | |
| Q2 | Amadeus office ID | |
| Q3 | Your bank, and the gateway it proposed | |
| Q4 | Payment methods besides cards at launch? | |
| Q5 | Agree with hosting on Azure (Paris), subject to your lawyer? | |
| Q6 | Your data protection lawyer, and your privacy contact | |
| Q7 | Any previous INPDP declaration? | |
| Q8 | Adults-only pilot until the children question is answered? | |
| Q9 | Company name, address, tax ID, licence category and number, IATA number, contacts | |
| Q10 | Who writes the legal texts? | |
| Q11 | Agency fee for cancellations or changes? | |
| Q12 | Service fee or markup on flights? | |
| Q13 | Your accountant or tax adviser | |
| Q14 | Previous ANCS security audit? | |
| Q15 | Website domain, sender email address, who manages the domain | |
| Q16 | Existing Microsoft 365 or Azure account? | |
| Q17 | Support owner, hours and channels | |
| Q18 | Staff who need dashboard access, and their roles | |
| Q19 | Agree with the launch choices? | |
| Q20 | Target demo or launch date | |

**Documents to send us when available:** Amadeus written answers; gateway written answers and test access details; company registration and licence; any previous INPDP filing; your lawyer's and accountant's written answers.
