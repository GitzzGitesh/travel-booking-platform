# Personal data processing inventory

**For the INPDP declaration and the transfer-abroad authorisation (Law 2004-63)**

Prepared for the agency's legal counsel. Draft, 12 October 2026.

## About this document

This document describes, in non-technical terms, how the agency's online travel platform processes personal data. It is meant to help counsel prepare:

1. the **prior declaration** of processing (Law 2004-63, article 7);
2. the **request for authorisation to transfer personal data abroad** (articles 50 to 52).

It describes how the software is **actually built**. It doesn't take a legal position. Where a legal assessment is needed, the text says **"For counsel"**. Fields marked **[Agency to complete]** need information only the agency has.

> **Status of the platform:** the platform is in development and runs in a test environment with simulated airline and payment systems. No real customer data is processed yet. The description below covers the planned production service: a pilot selling **flights only**.

## 1. Controller

| Item | Details |
|---|---|
| Controller | **[Agency to complete: company name, legal form, address, tax ID]** |
| Activity | Licensed travel agency (licence category and number: **[Agency to complete]**), IATA-accredited |
| Legal representative | **[Agency to complete]** |
| Person responsible for personal data within the agency | **[Agency to complete: name, role, contact]** |
| Website | **[Agency to complete: domain]** |
| Service | Online sale of airline tickets to individual customers. Hotels may be added later; that would be declared separately |

## 2. Processing operations

We suggest four processing operations. **For counsel:** confirm whether to declare them separately or as one.

| # | Processing | Purpose | Suggested legal basis (**for counsel**) | People concerned |
|---|---|---|---|---|
| 1 | **Flight bookings** | Search, price, book and issue flight tickets; take payment; send confirmations; manage changes, cancellations and refunds | Performance of the contract requested by the customer; express consent at checkout, including consent to send data to the airline and the reservation system (articles 27, 29 and 47) | Customers who book, and the passengers they enter |
| 2 | **Customer accounts** | Let customers sign in, see their trips and reuse saved passenger details | Contract; consent at account creation | Customers |
| 3 | **Staff access and audit** | Give agency staff access to the operations dashboard according to their role, and keep a record of their actions on bookings and payments | Security and record-keeping obligations of the controller (**for counsel**) | Agency staff |
| 4 | **Marketing** *(not used in the pilot)* | Newsletters and offers | Separate, express and specific consent (article 30) | Customers who opt in |

## 3. Data collected

| Category | Data | Why it is needed | Who it concerns |
|---|---|---|---|
| Passenger identity | Full legal name, date of birth, gender | Airlines require them to issue a ticket, and the date of birth sets the fare (adult, child, infant) | Passengers |
| Booker contact details | Email address, phone number | To send the confirmation and ticket, and to reach the customer about schedule changes | Customers |
| Travel documents **(sensitive)** | Passport or national ID number, nationality, expiry date | **Only when the airline or route requires it** (for example some international flights) | Passengers |
| Account | An internal identifier linked to the customer's sign-in account (no password is held by the agency; sign-in is handled by the identity provider, see section 5) | To link bookings to the customer | Customers |
| Bookings | Flights, dates, prices paid, booking and ticket references, history of status changes | To deliver, manage and account for the service | Customers and passengers |
| Payments | Payment reference from the payment gateway, amount, status, card brand and **last 4 digits only** | To track and reconcile payments and refunds | Customers |
| Staff activity | Staff identifier, role, actions taken, date and time, IP address and browser of audited actions | Security and accountability | Staff |
| Technical records | Error and performance records **without personal data** (names, emails, phone numbers, dates of birth and document numbers are deliberately excluded) | To operate and secure the service | (none identifiable) |

**Not collected:**

- **Card numbers and security codes.** Customers type their card details on the payment gateway's own secure page. They never reach the agency's systems.
- **Religion, health or other sensitive data** (article 14). Meal and medical assistance requests aren't taken online.
- Home address and frequent-flyer numbers.

**Source of the data:** the customer enters it directly on the website. No data is bought or obtained from third parties.

## 4. How long data is kept

| Data | Retention | What happens next |
|---|---|---|
| Travel document numbers | Until **30 days after the last flight** | Made permanently unreadable: the encryption key is destroyed |
| Passenger names, dates of birth, booker contact details | Until **25 months after the last flight** | Anonymised: the booking record stays, without identifying data |
| Bookings that were never completed (no ticket, no payment outstanding) | Document numbers deleted at once; other personal data anonymised after **30 days** | As above |
| Customer account link | Until the customer deletes the account | Deleted |
| Booking, payment and refund records (without personal data after anonymisation) | **10 years**, provisionally, for accounting obligations | Deleted |
| Staff security audit | 12 months | Deleted |
| Audit of money and administrative actions | Same as accounting records | Deleted |
| Technical records | 30 to 90 days | Deleted |

These periods are applied **automatically** by the platform. A **legal hold** can suspend deletion for a specific case (for example a dispute). Releasing a hold requires approval by a second authorised person.

**For counsel:**

- Confirm the 25-month and 10-year periods.
- Article 45 requires destruction formalities (a bailiff's report and an INPDP expert). Advise how this applies to automatic, scheduled deletion.

## 5. Recipients and transfers abroad

The table lists every organisation that receives personal data. The **"Transfer abroad"** column identifies what the authorisation request must cover.

| Recipient | Role | Data received | Location | Transfer abroad |
|---|---|---|---|---|
| **Amadeus** (via Amadeus Tunisie) | Global reservation system used to book and ticket flights | Passenger identity, booker contact details, travel document details when required, itinerary | Amadeus data centre in Germany (**[Agency to confirm with Amadeus]**) | **Yes** |
| **Airlines** on each booking | Carry the passenger; independent controllers | Same as above, received through Amadeus | Country of each airline | **Yes**, for foreign airlines |
| **Payment gateway** (**[Agency to complete: name]**) | Processes card payments on its own secure page | Order reference, amount; the card details the customer enters on the gateway's page | Tunisia (expected) | No (if confirmed) |
| **Hosting provider** (**[Agency to complete after the hosting decision]**). Option A: Microsoft Azure, data centre in France. Option B: a Tunisian data centre | Stores and runs the platform | All data above | France (option A) or Tunisia (option B) | **Yes under option A** |
| **Customer sign-in service** (Microsoft Entra External ID, proposed) | Manages customer accounts and passwords | Email address, sign-in information | **[Agency to confirm the data location chosen when the account is created]** | Probably yes |
| **Staff sign-in service** (Microsoft Entra ID, proposed) | Manages staff accounts | Staff identity | **[Agency to confirm]** | Probably yes |
| **Email sending service** (Microsoft Azure Communication Services, proposed) | Sends confirmations, tickets and refund notices | Email address and message content at the time of sending | Same as the hosting option | Under option A |
| **Monitoring service** (Microsoft Application Insights, proposed) | Technical monitoring | Technical records **without personal data** | Same as the hosting option | Under option A; no personal data |

**For counsel:**

- **Article 22** requires processors and their agents to be Tunisian residents. Advise whether foreign cloud providers (Microsoft) and the reservation system (Amadeus) can act as processors under this article.
- Advise whether **one** transfer-abroad authorisation request can cover all the foreign recipients listed above, and which **safeguards** to cite (contracts, encryption, data-protection terms).
- Many destination and processing countries are in the European Union (GDPR) and are parties to Council of Europe Convention 108, which Tunisia ratified (in force for Tunisia since 1 November 2017). Advise whether this supports the "adequate protection" condition of article 50.

## 6. Security measures

**Access control**
- Agency staff sign in through the company's identity provider with **mandatory two-factor authentication**.
- Each staff member sees only what their role permits.
- Customers can see **only their own** bookings. This is checked on every request and covered by automated tests.
- Sensitive operations (refunds above a threshold, goodwill payments, releasing a legal hold) require **approval by a second person**.

**Encryption**
- All traffic is encrypted (HTTPS).
- Data is encrypted at rest in the database.
- **Travel document numbers are encrypted individually**, with keys held in a separate key vault.
- Every read of a document number is recorded.

**Payment card security**
- Card data never reaches the agency's systems.
- The payment gateway's hosted page handles it, which keeps the agency outside the scope of most card-security (PCI DSS) obligations.

**No personal data in logs**
- The platform is designed so that names, emails, phone numbers, dates of birth and document numbers are never written to technical records.

**Audit trail**
- An append-only record keeps every staff action on bookings, payments and refunds, and every change of booking status.
- These records can't be modified or deleted.

**Data minimisation**
- Travel document details are requested only when the airline requires them.
- Email confirmations never contain document numbers or card data.

**Retention**
- Retention is automated (section 4), with a legal-hold mechanism.

**Secrets**
- Passwords and keys for suppliers and payment providers are kept in a secure key vault, never in the software code.

**For counsel:** advise whether a periodic IT security audit is required (the 2007 order on online travel agencies; decree-law 2023-17 on cybersecurity).

## 7. Rights of the people concerned

| Right (articles 32 to 42) | How it is handled |
|---|---|
| Information | A privacy notice on the website and at checkout, listing the purposes, recipients (including foreign ones) and retention periods. To be drafted with counsel |
| Access | The customer sees bookings and passenger details in their account; a full copy can be requested from the agency's privacy contact |
| Rectification | Customers can update their saved passenger details in their account; changes to a booked ticket go through the agency (airline rules apply) |
| Objection and deletion | Requests go to the agency's privacy contact; the platform supports anonymisation, subject to accounting retention |
| Contact | **[Agency to complete: privacy contact email and postal address]** |

## 8. Children and infants

Flights for children (2 to 11 years) and infants (under 2) need their name and date of birth. **Article 28** requires the consent of the guardian **and** authorisation from the family judge to process a child's data.

**Proposed approach until counsel advises:** the pilot sells to **adults only**.

**For counsel:** advise on a lawful, practical basis for booking children and infants online. For example, does the guardian's consent at booking suffice for travel purposes?

## 9. Summary of questions for counsel

1. Should the processing operations in section 2 be declared separately or together? Are the suggested legal bases correct?
2. Article 22: can Microsoft (hosting, sign-in, email) and Amadeus act as processors?
3. Can one transfer-abroad authorisation request cover all the foreign recipients in section 5? Which safeguards should we cite?
4. Do EU membership (GDPR) and Convention 108 support adequate protection under article 50?
5. Are the retention periods in section 4 appropriate (in particular 25 months and 10 years)?
6. How do the article 45 destruction formalities apply to automatic deletion?
7. Children and infants (article 28): what practical basis applies?
8. Is a periodic IT security audit required, and by whom?
9. What wording should the consent text at checkout and the privacy notice use (French and Arabic)?

## 10. Information the agency must complete

- Company details, legal representative and privacy contact (section 1)
- Website domain
- Name of the payment gateway (section 5)
- Hosting choice: Microsoft Azure in France, or a Tunisian data centre
- Location of Amadeus data processing, as confirmed by Amadeus
- Data location of the Microsoft sign-in accounts, when created
- Contracts or data-protection terms from Amadeus, Microsoft and the payment gateway, to attach to the request
