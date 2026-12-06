using System.Text;
using System.Text.Json;
using WebHop.Core;
using WebHop.Tests.Infrastructure;

namespace WebHop.Tests.Core
{
    /// <summary>
    /// What's ML-DSA-65's own: RFC 9964's example (its seed, public key, kid and signature, from the RFC's figure 4),
    /// AKP keys' members, and what a system without ML-DSA says.
    /// </summary>
    public class MLDsa65KeyTests
    {
        // RFC 9964 Appendix A.1, figure 4: the ML-DSA-65 key from the all-zero seed, and a JWS it signed
        private const string RfcKid = "Suiu29qbfuaBaR4Ats-c6XQBePB_OpAxAwcTR_0KXVM";
        private const string RfcPriv = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

        private static readonly string RfcPub = Joined("""
            QksvJn5Y1bO0TXGs_Gpla7JpUNV8YdsciAvPof6rRD8JQquL2619cIq7w1YHj22ZolInH-YsdAkeuUr7m5JkxQqIjg3-2AzV-yy9
            NmfmDVOevkSTAhnNT67RXbs0VaJkgCufSbzkLudVD-_91GQqVa3mk4aKRgy-wD9PyZpOMLzP-opHXlOVOWZ067galJN1h4gPbb0n
            vxxPWp7kPN2LDlOzt_tJxzrfvC1PjFQwNSDCm_l-Ju5X2zQtlXyJOTZSLQlCtB2C7jdyoAVwrftUXBFDkisElvgmoKlwBks23fU0
            tfjhwc0LVWXqhGtFQx8GGBQ-zol3e7P2EXmtIClf4KbgYq5u7Lwu848qwaItyTt7EmM2IjxVth64wHlVQruy3GXnIurcaGb_qWg7
            64qZmteoPl5uAWwuTDX292Sa071S7GfsHFxue5lydxIYvpVUu6dyfwuExEubCovYMfz_LJd5zNTKMMatdbBJg-Qd6JPuXznqc1UY
            C3CccEXCLTOgg_auB6EUdG0b_cy-5bkEOHm7Wi4SDipGNig_ShzUkkot5qSqPZnd2I9IqqToi_0ep2nYLBB3ny3teW21Qpccoom3
            aGPt5Zl7fpzhg7Q8zsJ4sQ2SuHRCzgQ1uxYlFx21VUtHAjnFDSoMOkGyo4gH2wcLR7-z59EPPNl51pljyNefgCnMSkjrBPyz1wiE
            T-uqi23f8Bq2TVk1jmUFxOwdfLsU7SIS30WOzvwD_gMDexUFpMlEQyL1-Y36kaTLjEWGCi2tx1FTULttQx5JpryPW6lW5oKw5RMy
            GpfRliYCiRyQePYqipZGoxOHpvCWhCZIN4meDY7H0RxWWQEpiyCzRQgWkOtMViwao6Jb7wZWbLNMebwLJeQJXWunk-gTEeQaMykV
            JobwDUiX-E_E7fSybVRTZXherY1jrvZKh8C5Gi5VADg5Vs319uN8-dVILRyOOlvjjxclmsRcn6HEvTvxd9MS7lKm2gI8BXIqhzgn
            TdqNGwTpmDHPV8hygqJWxWXCltBSSgY6OkGkioMAmXjZjYq_Ya9o6AE7WU_hUdm-wZmQLExwtJWEIBdDxrUxA9L9JL3weNyQtaGI
            tPjXcheZiNBBbJTUxXwIYLnXtT1M0mHzMqGFFWXVKsN_AIdHyv4yDzY9m-tuQRfbQ_2K7r5eDOL1Tj8DZ-s8yXG74MMBqOUvlglJ
            NgNcbuPKLRPbSDoN0E3BYkfeDgiUrXy34a5-vU-PkAWCsgAh539wJUUBxqw90V1Du7eTHFKDJEMSFYwusbPhEX4ZTwoeTHg--8Ys
            n4HCFWLQ00pfBCteqvMvMflcWwVfTnogcPsJb1bEFVSc3nTzhk6Ln8J-MplyS0Y5mGBEtVko_WlyeFsoDCWj4hqrgU7L-ww8vsCR
            SQfskH8lodiLzj0xmugiKjWUXbYq98x1zSnB9dmPy5P3UNwwMQdpebtR38N9I-jup4Bzok0-JsaOe7EORZ8ld7kAgDWa4K7BAxjc
            2eD540Apwxs-VLGFVkXbQgYYeDNG2tW1Xt20-XezJqZVUl6-IZXsqc7DijwNInO3fT5o8ZAcLKUUlzSlEXe8sIlHaxjLoJ-oubRt
            lKKUbzWOHeyxmYZSxYqQhSQj4sheedGXJEYWJ-Y5DRqB-xpy-cftxL10fdXIUhe1hWFBAoQU3b5xRY8KCytYnfLhsFF4O49xhnax
            3vuumLpJbCqTXpLureoKg5PvWfnpFPB0P-ZWQN35mBzqbb3ZV6U0rU55DvyXTuiZOK2Z1TxbaAd1OZMmg0cpuzewgueV-Nh_UubI
            qNto5RXCd7vqgqdXDUKAiWyYegYIkD4wbGMqIjxV8Oo2ggOcSj9UQPS1rD5u0rLckAzsxyty9Q5JsmKa0w8Eh7Jwe4Yob4xPVWWb
            Jfm916avRgzDxXo5gmY7txdGFYHhlolJKdhBU9h6f0gtKEtbiUzhp4IWsqAR8riHQs7lLVEz6P537a4kL1r5FjfDf_yjJDBQmy_k
            dWMDqaNln-MlKK8eENjUO-qZGy0Ql4bMZtNbHXjfJUuSzapA-RqYfkqSLKgQUOW8NTDKhUk73yqCU3TQqDEKaGAoTsPscyMm7u_8
            QrvUK8kbc-XnxrWZ0BZJBjdinzh2w-QvjbWQ5mqFp4OMgY94__tIU8vvCUNJiYA1RdyodlfPfH5-avpxOCvBD6C7ZIDyQ-6huGEQ
            EAb6DP8ydWIZQ8xY603DoEKKXkJWcP6CJo3nHFEdj_vcEbDQ-WESDpcQFa1fRIiGuALj-sEWcjGdSHyE8QATOcuWl4TLVzRPKAf4
            tCXx1zyvhJbXQu0jf0yfzVpOhPun4n-xqK4SxPBCeuJOkQ2VG9jDXWH4pnjbAcrqjveJqVti7huMXTLGuqU2uoihBw6mGqu_WSlO
            P2-XTEyRyvxbv2t-z9V6GPt1V9ceBukA0oGwtJqgD-q7NXFK8zhw7desI5PZMXf3nuVgbJ3xdvAlzkmm5f9RoqQS6_hqwPQEcclq
            1MEZ3yML5hc99TDtZWy9gGkhR0Hs3QJxxgP7bEqGFP-HjTPnJsrGaT6TjKP7qCxJlcFKLUr5AU_kxMULeUysWWtSGJ9mpxBvsyW1
            Juo
            """);

        private static readonly string RfcJws = Joined("""
            eyJhbGciOiJNTC1EU0EtNjUiLCJraWQiOiJTdWl1MjlxYmZ1YUJhUjRBdHMtYzZYUUJlUEJfT3BBeEF3Y1RSXzBLWFZNIn0.SXTi
            gJlzIGEgZGFuZ2Vyb3VzIGJ1c2luZXNzLCBGcm9kbywgZ29pbmcgb3V0IHlvdXIgZG9vci4.zmO9_0bLgJAegoVNymfRo4nGPK5l
            VtSFGnDbzfzYAD5mUEXpaBUg4itvZ8rAUZi4HLb59QqDQSBSpMXC0axajXOMV_YttfmwGgC6FMyaMRZkx-A92bGiNLutqX9jcwRL
            JqXjMkUGhz2YpHe_mV9QpxokRCH9K6jkyFZp4hZIwFXhRt1z0OGIa5rOoHKsxOCAUZhTXKiASb3vk9lUASW0-Y58WKT4rVmst7_d
            vk7FVbe9A9I21IH-Tqlg1zSMoI8ozh1aBSG92uPursBd5KRcOlJwhNUYJDgHScIHXM6Hzk6u98W5orKPHu1rDIK7rHJI4Zrui4wB
            jmQLsPE01LcZHRx4zexDCTMCGSojbL1FiT9CU3oUep4oWOytTEAf2eCi3qDD0iSrp5IslCueoNjtGOFSnUKlsnCeiZF-tNqTy1Kp
            J3ErTaNPcCzCvsEalhJwFa7NOWyQOEJUzcLaPY_VEFwcCX1Gk4bEI-1rLDiyZqkXgny-U2oRnll0d3u-e2S_Rg-_eL1H_XEbPs_k
            m-822G7JY9li4muZ5KVvfQf_5hza1V4GweqvmeWuZL1gBU2HPS7x1tWL798ALOk1rMnxsvBOPiSLxAEdPoIuw0_qMlKjTavJcDFa
            ihgCgGMUk5SjU65IWQS9t4rgxv9Idu0OCsozo9iCBqrVcnaOwUpkMhV6KeiXA7kQNcegVaMio40cjSyMiEkhGIOEOf8L6eohOh_b
            PPRYs-8NrZ-VOBJCa0ubJcDU1cTuGNCa7nWWxAqfVjcMyNDx9XHBYBnSOcFNfMP7S9nvqw3KC50U_t2PH5SfwS9w4DLvcgrlEP_g
            wSgOXuf-i0tRGLQly3IMB7O8QOnkofyFaCUDZeurFkGTpoBfT6lzbJznQAMIDPNcWUsRlNTXsH7atC1nxl4xDJLmmPLCxiErfxbC
            W5gMWox0kLDwfsFj57hsXG75cZ4jiBbq9b0VjD7Vkf8xlc06ExdzBhGXz8oJiaT5WHDsuzGtrFmh6diN1cO4Cxjr6KdNE8Ilyxsf
            XxQ4AI-0ke3gMyi0DOGeHgHuNc-JHD7oZ6njUMSTBkR1aUMNT7n_2nfFTDCdqW1HaMsMwIHfLOk6dayKXE1oMqY5Op8S5k_SAakn
            R0vNxmhlTA5h3bZJ28NZxM6R7D00_eBEYrH20rmRP7G7kXKzLvmWeaKAh4oQHiqjVhgauiePDRiMmjx0OhdQnMCtO8PWbx06Sivi
            Rn_5hswdVV08B48MVHqbM2AxCLLJYinC2Ep0302Uo0DI-rTNZ1Znn58kM7VCskcxDLsH9AYvPz-HQr3H7Xg0ElwjYn-jJXgZ_cdn
            LFt4_TuKQdpw_qhvyrNjOx0Mdc-1PrwoWqpA9sSv_pS5lwI2qNVHI2Vj2mZHByod1QUeOQExf3SBjP_FHEAUzUu1OK8M-1SQZGzJ
            T2su3a6ZnMnp0U5qdXyMONFoI2jJ2hDjt7QEQsLx-rvaLxZMJtc2z0MHdwJGAC_kug7XjH3SWQZzBu7zzreIaSwr2A2oobeZiAyd
            wb8LX2QsY9Jr_NphGAMAqzrpkuaMyBd_pFTKMp9s0GYxwyG1ZD9uRuPI9imA4CS7bt-O8YvbWg6eQ-qa9OqDlxNt3Xc32TniQFVx
            VxN6PDY33XXU-Rpvd1w47NZ48nkyJzjD8Xlbvk9p2ynxWHr-Sto5HXZdru4j8ETUW7ri3mEG1m_dxAbAe2kVbsBp2I1vQppugbmR
            exuMRLdYFIKqNm0qpQoWTr_k2t5KHnWolrSbFH7Usm8Pwyi4sNhh4_yRHADO2q2o19zCCx2plDSMeYI74CQPRGLlK_GLM4E5Bzfn
            y3E2eaE5_gQBTSGNHpQtJB0ipPwDjqsjDCXqXupCkRta1vxng4coi2-vWYvKu6mq9HhdovHAaWrZRyvuPPI4ZDN_NkmfQR8HogR6
            NLVhLlRp1cwMArSSDA3f8QlnjdbaeutxRXvFnCCjBk79ws8VGdWAuRmIWgoEFeVAVxkJjJ07zOW8I3kNfB6pnxsZmJwWAGqWc1Ul
            PmkNBstmSXinAzbdl-W-kn1XRDuhzTafHnkCbKS5XgJKsWD2FrhcnCaxxRxuxIGxijofjD4ihmJoYDFh1FYs9IcC-szEfMSekanW
            OIZCHd1fVzTSbLr5bNaOXR2sO1muFX7w22m8pBVD3fyOHK2JnK4FBCnEBrruMIDaqqu8Z4xesAHKfxY67w-25eUuvVCGL3xpXSyp
            90684ICkG4STztP1shLVsxKDA-37sKKplqemERlMPY4vDM1Np8JlVawbSGIuom20g6p2KV_zpIPwx9vd1nAiaeZbryf3N5gtL-dO
            q-c6uZhTCx9OLBtLGE3BcAmn5JFjMGQFxyTL07BluNu24Kf-lttGj9jzbwPZYrok-SnMilXGFEqB3D3cKCOlWjsgg_3cUW1uMp4K
            lWQvkimV9Pd7cY70w607jcYBJ3MlFZ8EeWeYPZ9qu6xwidA8XlLHxXxfLIJOgfpU8MTppfxdnMhqNSvH_Hx57oDphbUks5K1Z8-O
            4dSnNqQ-ZWbhaAydYQFDKuUF6HYTAvaWhJmACxhTkTp2t6-P3bev-FcdFIdszJC9LxWtJ96LY_GV4Qvp0hiIdyP1BukWNHtsXK2R
            xres3_4Cndg2BOGxVcKZ9YpQDCUy76GRbTCenqjD-SG5sVUEVha5yxbKArPr2-Xpgk8cuZBRSAdmPNRdxCgUtldfCLeL7xhJvryM
            ouxfQ75PMBaImHcsMd95075ePt_VkClUaUj55Y9E81FbOEchPfud2w3TtSvRPvB8-RgY8sLJUAclxcUGE4PnKSZJ7TIBUtHD6uyZ
            0-nC5KGxbXZsBEzUeHns4ix0Wmo6-6vAM4PGK3qRA1VAhtKXyvNcAfVccVi8KJMK9Mz2eIOXPATvyRy34Ltrcg8tcgK0ftYqEWYp
            AZ2fVpZBXcYfTIinuLN0-qLra388EZuu59jvmRD7mUv1msMWVMGVeBoNP3lJaJGGWK8iYyu4q7Grq-6WXr5qCz_7kwAtVJdb-zW8
            U3jLJ3tRSYlyjlpzeVAGjDQ6Yni5y9x4BF-5QUqcoGMLLglyx2WOCELT8IW7nsV21QnqqAbtCzZ76UtEdmUuEOTyqiKQZ0lrjMRm
            3YrCvJKxtR5thhTRka708NzBvwSRs-JxGG__EWjHhT-aB4VL3IL_oz3mt3iQoszfA-SzHcKU1laZMBuUCyxks6KiJgQGZRPXyaxx
            DtqZdaRP8Ic5CmuPeyu3kafi0L6LFijsUxnSGxTpgu7hfvcmowQijfE9_ylvg8k_EbI2miG11giODVCYb7k9Yjyriwc9dSUUZ7Xo
            iS24hWYUX6BGGQNN3wVHPkDkOVSDBYTjto99ulquryx4K_UMCu9sQVNxBfMh8tLN7O9-MXlnJbHfKfqFHiPGdIYOBpwuqJdAJiyi
            uSG3gJxMG_wuwNkBWoO--iOm6PIarCyvL8_P-tuUfT4zIgjJJ3o6YJhbo-q2K82ZFmHuILyzfDSGtHDZpZIR7XnRQWet90cJEHL5
            k653kvyEHJg0iUiE0iwNA5d_4gBq3vmw1J74hwAHx0Z_iYEcPS6hDGow8M8D7UJTZDkUV_86zj2YqGm_QC_aAeD__NP6sa61bI9-
            gTOzvYc0JiExKTDjOK9fIvHaV-HN4xr2vWner8o6jPyETvGM8D7aEezlUVOEFwALmhJPSMAq_Fk9JlcIUuC-ITJZNtNz9Awfiru3
            wkPja1bXN76WAuRHjia0x5ptgMCy2py_vSHZybfIS85ZjsOQ-i_e_niBzhyzXwzBaLEyEitbF4ZQx5c88lXKDMpe9tirAI6XAcqL
            f4UZkD8Wm2YV7hhVfxLQ1AWLekWE9DZljCtE-SbS1EWNGR8faXKCvaZznRyoqdWz8IN3w7KvaA_ZrEKkIXkkreztG6pI06DlDHCl
            _sU6rCOoyQf6y1AY77Ob4SdkSRoBHGgR6Uv-LrxHpyJ6trzccu0kqxubHrkW2yHcqe6enVf43zYwWKUeJJZ10bt3a92ziSne-3aj
            6v3guiKoJoLnV_9h8rUF6zorTWE-Tq58tYfb5SmGf4iCJ5cy9LTY0COIfwJtPkUmyBCZwUhWJnV24P5pOZPe_CckQ28xv5J7Zf4B
            vqrq_rhubFEhTJ5JvdMfz8Whc56WSHX7GRKEMqXVp3pHohBvOyT9BmotzIlibVklJy4gzkzUcjJJOld-BOaM_cnMiHpoyKXSJAXT
            NwXngzEpbvDP2Y0fnrgqDpO3RR3gINaZLRmeG0WI4wWBMMfw8PHjpyV17C_1hmfRI-darbZcX7PD3N4Rw4lBACyk_wnOHBcAS-5c
            LZEzNmFmhc4iO4msz_seQ1N0drbB0NoUVWBmcY3pGC9TiY6f6Pn-FBUnQkuBhIyPtgAAAAAAAAAABgwVHCUv
            """);

        private static readonly byte[] Data = Encoding.ASCII.GetBytes("eyJhbGciOiJNTC1EU0EtNjUifQ.eyJzdWIiOiJhcHAxIn0");

        [Test]
        public void The_thumbprint_is_over_alg_kty_and_pub()
        {
            Assert.That(KeyAlgorithm.MLDsa65.Thumbprint(Base64UrlText.Decode(RfcPub)), Is.EqualTo(RfcKid));
        }

        [Test]
        public void The_rfc_9964_example_key_reads_back_its_seed_expanding_to_its_pub()
        {
            // Reading checks that priv expands to pub: a known answer for key generation
            var key = ReadKey(RfcPub, RfcPriv);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(key.KeyId, Is.EqualTo(RfcKid));
                Assert.That(key.Algorithm, Is.EqualTo(IssuerKey.MLDsa65));
                Assert.That(key.HasPrivateKey, Is.True);
                Assert.That(key.Verify(Data, key.Sign(Data)), Is.True);
            }
        }

        [Test]
        public void The_rfc_9964_example_signature_verifies_and_no_changed_one_does()
        {
            var key = ReadKey(RfcPub);
            var parts = RfcJws.Split('.');
            var input = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
            var signature = Base64UrlText.Decode(parts[2]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Encoding.UTF8.GetString(Base64UrlText.Decode(parts[0])), Does.Contain("\"alg\":\"ML-DSA-65\""));
                Assert.That(signature, Has.Length.EqualTo(3309));
                Assert.That(key.Verify(input, signature), Is.True);
            }
            for (var i = 0; i < signature.Length; i += 7)
                Assert.That(key.Verify(input, Flip(signature, i * 8 + i % 8)), Is.False, $"signature byte {i}");
            for (var bit = 0; bit < input.Length * 8; bit += 11)
                Assert.That(key.Verify(Flip(input, bit), signature), Is.False, $"input bit {bit}");
        }

        [Test]
        public void New_keys_and_sets_are_ml_dsa_65_unless_told_otherwise()
        {
            var set = KeySet.Create([AudienceEntry.Parse("/")], algorithm: IssuerKey.ES256);
            set.Rotate(DateTimeOffset.UtcNow);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(IssuerKey.DefaultAlgorithm, Is.EqualTo(IssuerKey.MLDsa65));
                Assert.That(IssuerKey.Algorithms, Is.EqualTo(new[] { IssuerKey.MLDsa65, IssuerKey.ES256 }));
                Assert.That(IssuerKey.Generate().Algorithm, Is.EqualTo(IssuerKey.MLDsa65));
                Assert.That(KeySet.Create([AudienceEntry.Parse("/")]).SigningKey!.Algorithm, Is.EqualTo(IssuerKey.MLDsa65));
                Assert.That(set.SigningKey!.Algorithm, Is.EqualTo(IssuerKey.MLDsa65), "rotating makes a key of the default, whatever the old one's");
            }
        }

        [Test]
        public void A_key_is_written_as_rfc_9964_puts_it_and_its_public_form_has_no_priv()
        {
            var set = KeySet.Create([AudienceEntry.Parse("/")], algorithm: IssuerKey.MLDsa65);

            using var file = JsonDocument.Parse(set.ToJson());
            using var deployed = JsonDocument.Parse(set.ToPublicJson());
            var key = file.RootElement.GetProperty("keys")[0];
            var publicKey = deployed.RootElement.GetProperty("keys")[0];

            using (Assert.EnterMultipleScope())
            {
                Assert.That(key.EnumerateObject().Select(m => m.Name), Is.EqualTo(new[] { "kty", "pub", "priv", "alg", "kid" }));
                Assert.That(key.GetProperty("kty").GetString(), Is.EqualTo("AKP"));
                Assert.That(key.GetProperty("alg").GetString(), Is.EqualTo("ML-DSA-65"));
                Assert.That(Base64UrlText.Decode(key.GetProperty("pub").GetString()!), Has.Length.EqualTo(1952));
                Assert.That(Base64UrlText.Decode(key.GetProperty("priv").GetString()!), Has.Length.EqualTo(32));
                Assert.That(publicKey.EnumerateObject().Select(m => m.Name), Is.EqualTo(new[] { "kty", "pub", "alg", "kid" }));
            }
        }

        [Test]
        public void A_priv_of_another_key_is_refused()
        {
            var other = Base64UrlText.Encode(Enumerable.Repeat((byte)1, 32).ToArray());

            var error = Assert.Throws<FormatException>(() => ReadKey(RfcPub, other));
            Assert.That(error.Message, Does.Contain("its priv doesn't belong to its pub"));
        }

        [TestCase("pub", 1951)]
        [TestCase("pub", 1953)]
        [TestCase("pub", 0)]
        [TestCase("priv", 31)]
        [TestCase("priv", 33)]
        [TestCase("priv", 4032)]    // the expanded private key, which RFC 9964 leaves out: priv is the seed
        public void A_pub_or_priv_of_another_size_is_refused(string member, int size)
        {
            var value = Base64UrlText.Encode(new byte[size].Select((_, i) => (byte)(i + 1)).ToArray());

            var error = Assert.Throws<FormatException>(() => ReadKey(member == "pub" ? value : RfcPub, member == "priv" ? value : RfcPriv));
            Assert.That(error.Message, Does.Contain($"{member} is not {(member == "pub" ? 1952 : 32)} bytes of base64url"));
        }

        [TestCase("padded")]
        [TestCase("unused bits set")]
        [TestCase("standard alphabet")]
        public void A_pub_must_be_spelled_canonically(string spelling)
        {
            // Lenient decoders read each of these as the very same bytes
            var respelled = spelling switch
            {
                "padded" => RfcPub + "=",
                "unused bits set" => RfcPub[..^1] + (char)(RfcPub[^1] + 1),
                "standard alphabet" => RfcPub.Replace('-', '+').Replace('_', '/'),
                _ => throw new ArgumentException(spelling),
            };
            Assert.That(respelled, Is.Not.EqualTo(RfcPub));

            var error = Assert.Throws<FormatException>(() => ReadKey(respelled));
            Assert.That(error.Message, Does.Contain("pub is not 1952 bytes of base64url"));
        }

        [TestCase("alg", "ML-DSA-44", "is for ML-DSA-44")]
        [TestCase("alg", "ML-DSA-87", "is for ML-DSA-87")]
        [TestCase("alg", "ES256", "not an EC key")]
        [TestCase("kty", "EC", "not an AKP key")]
        [TestCase("kty", "OKP", "not an AKP key")]
        public void An_akp_key_must_be_ml_dsa_65(string member, string value, string message)
        {
            // Refused before ML-DSA is needed, so this holds everywhere
            var key = new Dictionary<string, string?> { ["kty"] = "AKP", ["pub"] = RfcPub, ["alg"] = "ML-DSA-65", ["kid"] = RfcKid };
            key[member] = value;

            var error = Assert.Throws<FormatException>(() => Read(key));
            Assert.That(error.Message, Does.Contain(message));
        }

        private static IssuerKey ReadKey(string pub, string? priv = null) =>
            Read(new Dictionary<string, string?> { ["kty"] = "AKP", ["pub"] = pub, ["priv"] = priv, ["alg"] = "ML-DSA-65", ["kid"] = RfcKid });

        private static IssuerKey Read(Dictionary<string, string?> members)
        {
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(members.Where(p => p.Value is not null).ToDictionary()));
            return IssuerKey.Read(document.RootElement);
        }

        /// <summary>The RFC's text as one string: the figure's lines, as wrapped here, joined.</summary>
        private static string Joined(string lines) => string.Concat(lines.Split('\n').Select(l => l.Trim()));

        private static byte[] Flip(byte[] bytes, int bit)
        {
            var copy = (byte[])bytes.Clone();
            copy[bit / 8] ^= (byte)(1 << (bit % 8));
            return copy;
        }
    }
}
